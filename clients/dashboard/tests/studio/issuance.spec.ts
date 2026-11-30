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
test("previews watermarked samples for the current roster", async ({ page }) => {
  await samples(page);
  const pdf = await page.getByRole("link", { name: "Open PDF in a new tab" }).getAttribute("href");
  const contents = await (await page.request.get(new URL(pdf!, origin).href)).body();
  expect(contents.toString()).toContain("%PDF-");
  expect(contents.toString()).toContain("SAMPLE - NOT FOR ISSUE");
});
