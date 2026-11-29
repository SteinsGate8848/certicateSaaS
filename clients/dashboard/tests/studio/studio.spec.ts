import path from "node:path";
import { test, expect, type Page } from "@playwright/test";
import { createServer, type ViteDevServer } from "vite";
import type { Draft } from "../../src/api/certificate-studio";

// A shared contract server gives two independent browser tabs a real concurrency boundary.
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

async function createSample(page: Page) {
  await page.goto(origin + "/studio-preview");
  await page.getByRole("button", { name: "Create draft" }).click();
  await expect(page.getByText("Saved · Revision 2")).toBeVisible();
  await expect(page.locator("svg image")).toHaveAttribute("href", /signature-read/);
}
test("all paper presets persist through reload with the sample inside the page", async ({ page }) => {
  for (const [id, width, height] of [
    ["a4-landscape", 297, 210], ["a4-portrait", 210, 297],
    ["letter-landscape", 279.4, 215.9], ["letter-portrait", 215.9, 279.4],
  ] as const) {
    await page.goto(origin + "/studio-preview");
    await page.getByRole("combobox", { name: "Paper format" }).selectOption(id);
    await page.getByRole("button", { name: "Create draft" }).click();
    await expect(page.getByText("Saved · Revision 2")).toBeVisible();
    await page.reload();
    await expect(page.locator("svg[viewBox]").and(page.getByRole("group", { name: "Canvas" }))).toHaveAttribute("viewBox", `0 0 ${width} ${height}`);
    const { scene } = await savedDraft(page);
    expect([scene.page.widthMm, scene.page.heightMm]).toEqual([width, height]);
    for (const { boxMm: [x, y, w, h] } of scene.elements) {
      expect(x + w).toBeLessThanOrEqual(width);
      expect(y + h).toBeLessThanOrEqual(height);
    }
  }
});

test("an unavailable draft reopens the studio home, while a network failure can be retried", async ({ page }) => {
  await createSample(page);
  await page.route("**/certificates/drafts/*", (route) => route.abort(), { times: 1 });
  await page.reload();
  await page.getByRole("alert").getByRole("button", { name: "Retry" }).click();
  await expect(page.getByText("Saved · Revision 2")).toBeVisible();
  await page.route("**/certificates/drafts/*", (route) => route.fulfill({ status: 404, json: { code: "DRAFT_NOT_FOUND" } }));
  await page.reload();
  await expect(page).toHaveURL(origin + "/studio");
  await expect(page.getByRole("button", { name: "Create draft" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Resume last draft" })).toHaveCount(0);
});
async function savedDraft(page: Page): Promise<Draft> {
  const id = new URL(page.url()).pathname.split("/").pop();
  const response = await page.request.get(origin + "/api/v1/certificates/drafts/" + id, { headers: { authorization: "Bearer fixture", tenant: "acme" } });
  expect(response.status()).toBe(200);
  return response.json();
}
test("hides the studio and skips draft requests without design permission", async ({ page }) => {
  await page.route("**/identity/permissions", (route) => route.fulfill({ json: [] }));
  const calls: string[] = [];
  page.on("request", (req) => { if (req.url().includes("/certificates/")) calls.push(req.url()); });
  await page.goto(origin + "/studio-preview");
  await expect(page.getByText("Certificate design permission is required.")).toBeVisible();
  await expect(page.getByRole("link", { name: "Certificate studio" })).toHaveCount(0);
  expect(calls).toEqual([]);
});
