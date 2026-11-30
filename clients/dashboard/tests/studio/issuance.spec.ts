import path from "node:path";
import { readFile } from "node:fs/promises";
import { test, expect, type Page } from "@playwright/test";
import { createServer, type ViteDevServer } from "vite";

test.describe.configure({ mode: "default", timeout: 75000 });
let server: ViteDevServer;
let origin: string;
test.beforeAll(async () => {
  server = await createServer({ configFile: path.resolve("tests/studio/preview.config.ts"), logLevel: "error", server: { port: 0, hmr: false } });
  await server.listen();
  const address = server.httpServer!.address();
  if (!address || typeof address === "string") throw new Error("Missing preview port");
  origin = "http://127.0.0.1:" + address.port;
});
test.afterAll(async () => { await server?.close(); });

async function samples(page: Page, scenario = "retry") {
  await page.goto(origin + "/studio-preview?issuance&scenario=" + scenario);
  await page.getByRole("button", { name: "Select all ready records" }).click();
  await page.getByRole("button", { name: "Generate representative samples" }).click();
  await expect(page.locator('iframe[title="Watermarked certificate PDF"]')).toBeVisible();
}
async function price(page: Page) {
  await page.getByRole("link", { name: "Continue to quote" }).click();
  await page.getByRole("button", { name: "Request quote" }).click();
}
async function download(page: Page, name: string) {
  const waiting = page.waitForEvent("download");
  await page.getByRole("button", { name, exact: true }).click();
  const item = await waiting;
  expect(await item.failure()).toBeNull();
  return readFile((await item.path())!);
}

test("watermarked PDF, hosted payment return, partial downloads, technical retry and zero-cost reissue", async ({ page }) => {
  const orders: string[] = [];
  const exports: { orderId: string; retryOfJobId?: string }[] = [];
  page.on("request", (r) => {
    if (r.url().endsWith("/orders") && r.method() === "POST") orders.push(r.headers()["idempotency-key"]);
    if (r.url().endsWith("/exports")) exports.push(r.postDataJSON());
  });
  await samples(page);
  const pdf = await page.getByRole("link", { name: "Open PDF in a new tab" }).getAttribute("href");
  const contents = await (await page.request.get(new URL(pdf!, origin).href)).body();
  expect(contents.toString()).toContain("%PDF-");
  expect(contents.toString()).toContain("SAMPLE - NOT FOR ISSUE");
  await price(page);
  await expect(page.getByText("Selected 92 · Billable 92")).toBeVisible();
  await expect(page.getByText("Total · $9.20 USD")).toBeVisible();
  await page.route("**/batches/*/orders", async (r) => { await r.fetch(); await r.abort(); }, { times: 1 });
  await page.getByRole("button", { name: "Create order and pay" }).click();
  await page.getByRole("button", { name: "Create order and pay" }).click();
  await expect(page.getByRole("heading", { name: "Test checkout" })).toBeVisible();
  expect(orders).toHaveLength(2); expect(orders[0]).toBe(orders[1]);
  await page.getByRole("link", { name: "Return without paying" }).click();
  await expect(page.getByText("Waiting for payment confirmation.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Generate certificates" })).toHaveCount(0);
  await page.getByRole("link", { name: "Continue payment" }).click();
  await page.getByRole("button", { name: "Confirm test payment" }).click();
  await expect(page.getByText("Succeeded 90 · Failed 2")).toBeVisible();
  const originalDelivery = page.url();
  const partial = await download(page, "Download ZIP");
  expect(partial.readUInt32LE(partial.length - 22)).toBe(0x06054b50);
  expect(partial.readUInt16LE(partial.length - 12)).toBe(90);
  const single = await download(page, "Download PDF · r1");
  expect(single.toString()).toContain("Participant 1");
  expect(single.toString()).not.toContain("NOT FOR ISSUE");
  await page.getByRole("button", { name: "Retry technical failures" }).click();
  await expect(page.getByText("Succeeded 92 · Failed 0")).toBeVisible();
  expect(exports).toHaveLength(1);
  expect(exports[0].retryOfJobId).toBeTruthy();
  await expect(page.getByText("Settled · $9.20")).toBeVisible();
  await page.reload();
  const complete = await download(page, "Download ZIP");
  expect(complete.readUInt16LE(complete.length - 12)).toBe(92);
  await page.getByRole("button", { name: "Get a new quote" }).click();
  await page.getByRole("button", { name: "Request quote" }).click();
  await expect(page.getByText("Selected 92 · Billable 0")).toBeVisible();
  await page.getByRole("button", { name: "Confirm zero-cost order" }).click();
  await expect(page.getByRole("button", { name: "Generate certificates" })).toBeVisible();
  await page.getByRole("button", { name: "Generate certificates" }).click();
  await expect(page.getByText("Succeeded 90 · Failed 2")).toBeVisible();
  await page.evaluate(() => sessionStorage.clear());
  await page.goto(originalDelivery);
  await page.getByRole("button", { name: "Recover delivery task" }).click();
  const restored = await download(page, "Download ZIP");
  expect(restored.readUInt16LE(restored.length - 12)).toBe(92);
  await page.getByRole("link", { name: "Issuance history", exact: true }).last().click();
  await expect(page.getByRole("link", { name: "Workshop roster" }).first()).toBeVisible();
});

test("sample a review row, quote all except one across pages, and recover an occupied order", async ({ page }) => {
  await samples(page);
  await page.getByLabel("Select record 1", { exact: true }).uncheck();
  await page.getByRole("button", { name: "Needs review · 2" }).click();
  await page.getByRole("button", { name: "Preview record 12", exact: true }).click();
  await expect(page.getByLabel("Sample record and reason").locator("option:checked")).toHaveText("r12 · Selected record");
  const quoteRequest = page.waitForRequest((r) => r.url().endsWith("/quotes"));
  await price(page);
  const chosen = (await quoteRequest).postDataJSON().selection;
  expect(chosen.mode).toBe("selected"); expect(chosen.rowIds).toHaveLength(91);
  expect(chosen.rowIds).not.toContain("r1"); expect(chosen.rowIds).toContain("r98");
  await expect(page.getByText("Selected 91 · Billable 91")).toBeVisible();
  let orderId = "";
  await page.route("**/batches/*/orders", async (r) => {
    const real = await r.fetch(); orderId = (await real.json()).orderId;
    await r.fulfill({ status: 409, json: { code: "ORDER_OCCUPIED", existingOrderId: orderId, detail: "Records already reserved." } });
  });
  await page.getByRole("button", { name: "Create order and pay" }).click();
  await expect(page.getByText("Waiting for payment confirmation.")).toBeVisible();
  await expect(page.getByText(orderId, { exact: false })).toBeVisible();
  await expect(page).toHaveURL(new RegExp("orderId=" + orderId));
});

test("a new validation clears preview eligibility and history restores a delivery without its current order pointer", async ({ page }) => {
  await samples(page, "no-zip");
  const base = page.url().replace(/\/review$/, "");
  await page.getByRole("link", { name: "Prepare batch", exact: true }).click();
  await page.getByRole("button", { name: "Confirm rules and validate" }).click();
  await expect(page.getByRole("button", { name: "Confirm rules and validate" })).toBeEnabled();
  await page.getByRole("link", { name: "View validation results" }).click();
  await expect(page.getByText("Generate samples for the current roster validation", { exact: false })).toBeVisible();
  await expect(page.getByRole("link", { name: "Continue to quote" })).toHaveCount(0);
  await page.getByLabel("Select record 1", { exact: true }).check();
  await page.getByRole("button", { name: "Preview selected records" }).click();
  await expect(page.getByLabel("Sample record and reason").locator("option:checked")).toHaveText("r1 · Selected record");
  await price(page);
  await expect(page.getByText("Selected 1 · Billable 1")).toBeVisible();
  await page.getByRole("button", { name: "Create order and pay" }).click();
  await page.getByRole("button", { name: "Confirm test payment" }).click();
  await expect(page.getByText("Succeeded 1 · Failed 0")).toBeVisible();
  await expect(page.getByRole("button", { name: "Download ZIP" })).toHaveCount(0);
  await page.getByRole("button", { name: "Rebuild ZIP" }).click();
  await expect(page.getByRole("button", { name: "Download ZIP" })).toBeVisible();
  await expect(page.getByText("Settled · $0.10")).toBeVisible();
  await page.route("**/certificates/batches/" + new URL(base).pathname.split("/").pop(), async (r) => {
    const resp = await r.fetch(); await r.fulfill({ response: resp, json: { ...await resp.json(), orderId: null } });
  });
  await page.evaluate(() => sessionStorage.clear());
  await page.goto(base);
  await expect(page.getByRole("button", { name: "Download PDF · r1" })).toBeVisible();
  for (let n = 0; n < 21; n++) await page.request.get(origin + "/studio-preview?batch");
  await page.goto(origin + "/batches");
  await expect(page.getByRole("main").getByRole("listitem")).toHaveCount(20);
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await expect(page.getByRole("button", { name: "Previous", exact: true })).toBeEnabled();
  await expect(page.getByRole("main").getByRole("listitem").first()).toBeVisible();
});

test("expired quote, closed partial order, refund balance and single files without an archive", async ({ page }) => {
  await samples(page, "refund");
  await page.route("**/batches/*/quotes", async (r) => {
    const response = await r.fetch(); const quote = await response.json();
    await r.fulfill({ response, json: { ...quote, expiresAt: new Date(Date.now() - 1000).toISOString() } });
  }, { times: 1 });
  await price(page);
  await expect(page.getByText("This quote expired.", { exact: false })).toBeVisible();
  await expect(page.getByRole("button", { name: "Create order and pay" })).toBeDisabled();
  await page.getByRole("button", { name: "Request quote" }).click();
  await page.getByRole("button", { name: "Create order and pay" }).click();
  await page.getByRole("button", { name: "Confirm test payment" }).click();
  await expect(page.getByText("Settled · $9.00")).toBeVisible();
  await expect(page.getByText("Adjustment · $0.20 · pending")).toBeVisible();
  await expect(page.getByRole("button", { name: "Retry technical failures" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Get a new quote" })).toBeVisible();
  await page.route("**/certificates/jobs/*", async (route) => {
    const resp = await route.fetch(), data = await resp.json();
    await route.fulfill({ response: resp, json: { ...data, result: { ...data.result, zipFileId: null } } });
  });
  await page.reload();
  await expect(page.getByText("The archive is unavailable.", { exact: false })).toBeVisible();
  await expect(page.getByRole("button", { name: "Download ZIP" })).toHaveCount(0);
  expect((await download(page, "Download PDF · r1")).toString()).toContain("%PDF-");
});
