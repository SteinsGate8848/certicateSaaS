import path from "node:path";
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
test("watermarked PDF, idempotent checkout and payment return", async ({ page }) => {
  const orders: string[] = [];
  page.on("request", (r) => {
    if (r.url().endsWith("/orders") && r.method() === "POST") orders.push(r.headers()["idempotency-key"]);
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
  await expect(page.getByText("authorized", { exact: false })).toBeVisible();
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

