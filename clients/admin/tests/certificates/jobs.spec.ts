import { randomUUID } from "node:crypto";
import { resolve } from "node:path";
import { test, expect } from "@playwright/test";
import { createServer, type ViteDevServer } from "vite";

test.describe.configure({ mode: "default" });
let server: ViteDevServer;
let origin: string;
test.beforeAll(async () => {
  server = await createServer({ configFile: resolve("tests/certificates/preview.config.ts"), logLevel: "error", server: { port: 0, hmr: false } });
  await server.listen();
  const address = server.httpServer!.address();
  if (!address || typeof address === "string") throw new Error("Missing preview port");
  origin = "http://127.0.0.1:" + address.port;
});
test.afterAll(async () => { await server?.close(); });

test("operator can retry a technical failure once and track the child through the ops endpoint", async ({ page }) => {
  const requests: { path: string; reason: string; key: string }[] = [];
  const tenantJobRequests: string[] = [];
  page.on("request", (r) => {
    if (r.url().endsWith("/retry")) requests.push({ path: r.url(), reason: r.postDataJSON().reason, key: r.headers()["idempotency-key"] });
    if (r.url().includes("/api/v1/certificates/jobs")) tenantJobRequests.push(r.url());
  });
  await page.goto(origin + "/ops-preview");
  await expect(page.getByRole("link", { name: "Certificate jobs", exact: true })).toBeVisible();
  const eligible = page.getByRole("article").filter({ hasText: "STORAGE_TIMEOUT" });
  const closed = page.getByRole("article").filter({ hasText: "INVALID_DATA" });
  await expect(closed.getByRole("button")).toHaveCount(0);
  const button = eligible.getByRole("button", { name: "Retry technical failure" });
  await eligible.getByLabel("Reason for retry").fill("   ");
  await expect(button).toBeDisabled();
  await eligible.getByLabel("Reason for retry").fill("  Storage service restored  ");
  await button.dblclick();
  await expect(page.getByText("Succeeded", { exact: true })).toBeVisible();
  expect(requests).toHaveLength(1);
  expect(requests[0].reason).toBe("Storage service restored");
  expect(requests[0].key).toBeTruthy();
  expect(tenantJobRequests).toEqual([]);
  const child = new URL(page.url()).searchParams.get("jobId");
  expect(child).toBeTruthy();
  await page.reload();
  await expect(page.getByRole("article")).toHaveCount(1);
  await expect(page.getByRole("heading", { level: 2 })).toContainText(child!);
  await page.getByRole("link", { name: "View jobs for this order" }).click();
  await expect(page.getByRole("article")).toHaveCount(3);
  await expect(page.getByRole("button", { name: "Retry technical failure" })).toHaveCount(0);
});

test("lost retry response reuses the actor's original key and reason after reopening the source", async ({ page }) => {
  await page.goto(origin + "/ops-preview");
  await expect(page.getByRole("article")).toHaveCount(2);
  const source = await page.getByRole("article").filter({ hasText: "STORAGE_TIMEOUT" }).locator("h2 span").innerText();
  const orderId = new URL(page.url()).searchParams.get("orderId");
  const snapshot = { jobId: source, tenantId: "acme", kind: "export", status: "partiallySucceeded", orderId, orderStatus: "authorized", failed: 2, retryable: true };
  await page.route("**/ops/certificates/jobs?jobId=" + source, (r) => r.fulfill({ json: { items: [snapshot] } }));
  await page.goto(origin + "/operations/certificates?jobId=" + source);
  const keys: string[] = [];
  let acceptedId = "";
  await page.route("**/jobs/*/retry", async (r) => {
    const response = await r.fetch();
    expect(response.status()).toBe(202);
    const child = (await response.json()).jobId;
    keys.push(r.request().headers()["idempotency-key"]);
    if (keys.length === 1) { acceptedId = child; await r.abort(); }
    else { expect(child).toBe(acceptedId); await r.fulfill({ response }); }
  });
  await page.getByLabel("Reason for retry").fill("Retry after storage recovery");
  await page.getByRole("button", { name: "Retry technical failure" }).click();
  await expect(page.getByRole("alert")).toBeVisible();
  await page.reload();
  await expect(page.getByLabel("Reason for retry")).toHaveValue("Retry after storage recovery");
  await page.getByRole("button", { name: "Retry technical failure" }).click();
  await expect(page.getByText("Succeeded", { exact: true })).toBeVisible();
  expect(keys).toHaveLength(2);
  expect(keys[0]).toBe(keys[1]);
});

test("exact lookup handles unknown IDs, order-only receipts, and fresh access denial", async ({ page }) => {
  await page.goto(origin + "/ops-preview?role=viewer");
  await expect(page.getByRole("article")).toHaveCount(2);
  await expect(page.getByRole("button", { name: "Retry technical failure" })).toHaveCount(0);
  const order = page.getByRole("textbox", { name: "Order ID" });
  await order.fill("bad");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.getByText("Enter a complete job or order ID", { exact: false })).toBeVisible();
  await order.fill(randomUUID());
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.getByText("No jobs match this ID.")).toBeVisible();
  const id = new URL(page.url()).searchParams.get("orderId");
  const filter = "**/ops/certificates/jobs?orderId=" + id;
  await page.route(filter, (r) => r.fulfill({ json: { items: [{ jobId: null, orderId: id, status: "awaitingPayment", kind: "order", tenantId: "acme", orderStatus: "awaitingPayment", retryable: false, quotedAmountMinor: 920, currency: "USD" }] } }));
  await page.getByRole("button", { name: "Refresh" }).click();
  await expect(page.getByRole("article").getByRole("heading")).toContainText("Order ID");
  await expect(page.getByText(/USD\s*9.20/)).toBeVisible();
  await page.route(filter, (r) => r.fulfill({ status: 403, json: { detail: "Access revoked" } }));
  await page.getByRole("button", { name: "Refresh" }).click();
  await expect(page.getByRole("alert")).toContainText("Access revoked");
  await expect(page.getByRole("article")).toHaveCount(0);
});

test("mobile navigation grants access to a viewer and hides the entry for a tenant", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  for (const role of ["viewer", "tenant-with-grant"]) {
    await page.goto(origin + "/ops-preview?role=" + role);
    const nav = page.getByRole("button", { name: "Open navigation menu" });
    await nav.click();
    const link = page.getByRole("link", { name: "Certificate jobs", exact: true });
    if (role === "viewer") await expect(link).toBeVisible();
    else await expect(link).toHaveCount(0);
  }
});

for (const role of ["tenant", "tenant-with-grant", "unprivileged"]) {
  test(role + " cannot open the route or query operations", async ({ page }) => {
    const calls: string[] = [];
    page.on("request", (r) => { if (r.url().includes("/api/v1/ops/")) calls.push(r.url()); });
    await page.goto(origin + "/ops-preview?role=" + role);
    await expect(page.getByRole("heading", { name: /permissions to view this surface/i })).toBeVisible();
    await expect(page.getByRole("link", { name: "Certificate jobs", exact: true })).toHaveCount(0);
    expect(calls).toEqual([]);
  });
}
