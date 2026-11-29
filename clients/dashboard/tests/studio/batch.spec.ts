import path from "node:path";
import { test, expect, type Page } from "@playwright/test";
import { createServer, type ViteDevServer } from "vite";
import { sampleCsv } from "./batch-contract";

test.describe.configure({ mode: "default" });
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

async function choose(page: Page, text: string) {
  await page.getByLabel("Choose a UTF-8 CSV file").setInputFiles({ name: "roster.csv", mimeType: "application/vnd.ms-excel", buffer: Buffer.from(text) });
}
async function importSample(page: Page) {
  await page.goto(origin + "/studio-preview?batch");
  await choose(page, sampleCsv());
  await expect(page.getByText("File preview · roster.csv · 100 records")).toBeVisible();
  await page.getByRole("button", { name: "Upload and import" }).click();
  await expect(page.getByText("Imported roster · 100 records")).toBeVisible();
}

test("preview is local, rejects invalid quoting, and resumes a private upload across lost import acknowledgement", async ({ page }) => {
  test.setTimeout(45000);
  let uploads = 0;
  const keys: string[] = [];
  page.on("request", (req) => { if (req.url().endsWith("/upload-url")) uploads++; });
  await page.goto(origin + "/studio-preview?batch");
  await choose(page, 'A,B\r\n"unfinished');
  await expect(page.getByRole("alert").filter({ hasText: "quotation marks" })).toBeVisible();
  await choose(page, '\ufeffUnknown,Notes,Notes\r\nOne,"first, ""quote""\nnext",Last');
  await expect(page.getByText('first, "quote" next')).toBeVisible();
  expect(uploads).toBe(0);
  await page.route("**/batches/*/imports", async (route) => {
    keys.push(route.request().headers()["idempotency-key"]);
    if (keys.length === 1) { await route.fetch(); await route.abort(); }
    else await route.continue();
  });
  await page.getByRole("button", { name: "Upload and import" }).dblclick({ delay: 5 });
  await expect(page.getByText("Private upload complete · roster.csv")).toBeVisible();
  await page.getByRole("button", { name: "Continue import" }).click();
  await page.reload();
  await expect(page.getByText("Imported roster · 1 records")).toBeVisible();
  expect(uploads).toBe(1);
  expect(keys).toHaveLength(2);
  expect(keys[0]).toBe(keys[1]);
  await choose(page, sampleCsv());
  await expect(page.getByRole("button", { name: "Upload and import" })).toBeDisabled();
  await page.getByRole("checkbox", { name: /Replace the roster/ }).check();
  await page.getByRole("button", { name: "Upload and import" }).click();
  await expect(page.getByText("Imported roster · 100 records")).toBeVisible();
});

test("batch viewers can read an existing roster, and the server can restrict replacement", async ({ page, browser }) => {
  await importSample(page);
  await page.route("**/certificates/batches/*", async (route) => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), status: "locked" } });
  });
  await page.reload();
  await expect(page.getByText("This batch is locked for issuance.", { exact: false })).toBeVisible();
  await expect(page.getByLabel("Choose a UTF-8 CSV file")).toBeDisabled();
  const viewer = await browser.newPage();
  try {
    await viewer.route("**/identity/permissions", (route) => route.fulfill({ json: ["Permissions.Certificates.Drafts.View"] }));
    await viewer.goto(origin + "/studio-preview");
    await viewer.waitForURL(origin + "/studio");
    await viewer.goto(page.url());
    await expect(viewer.getByLabel("Choose a UTF-8 CSV file")).toBeDisabled();
    await expect(viewer.getByText("Imported roster · 100 records")).toBeVisible();
  } finally { await viewer.close(); }
});
