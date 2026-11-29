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
const layer = (page: Page, name: string) => page.locator("svg g[role=button]").and(page.getByRole("button", { name, exact: true }));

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
async function requestGold(page: Page) {
  await page.getByRole("textbox", { name: "AI revision" }).fill("Change only the title to gold.");
  await page.getByRole("button", { name: "Request edit" }).click();
}

test("keeps chat left of the preview and properties, and fits portrait paper on narrow screens", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(origin + "/studio-preview");
  await page.getByRole("combobox", { name: "Paper format" }).selectOption("a4-portrait");
  await page.getByRole("button", { name: "Create draft" }).click();
  await expect(page.getByText("Saved · Revision 2")).toBeVisible();
  const chat = page.getByRole("region", { name: "AI revision" });
  const preview = page.getByRole("region", { name: "Preview", exact: true });
  const properties = page.getByRole("region", { name: "Properties" });
  for (const width of [1440, 1024, 390]) {
    await page.setViewportSize({ width, height: 900 });
    const [left, top, bottom, paper] = await Promise.all(
      [chat, preview, properties, page.getByRole("group", { name: "Canvas" })].map((item) => item.boundingBox()),
    );
    expect(bottom!.y).toBeGreaterThanOrEqual(top!.y + top!.height - 1);
    if (width > 390) {
      expect(left!.x + left!.width).toBeLessThanOrEqual(top!.x + 1);
      expect(left!.height).toBeGreaterThanOrEqual(top!.height + bottom!.height - 1);
    } else {
      expect(left!.y).toBeGreaterThanOrEqual(bottom!.y + bottom!.height - 1);
    }
    expect(paper!.width / paper!.height).toBeCloseTo(210 / 297, 2);
    expect(paper!.height).toBeLessThan(top!.height);
    expect(top!.x + top!.width).toBeLessThanOrEqual(width);
  }
});

test("keeps completed chat turns when a designer sends the next edit", async ({ page }) => {
  await createSample(page);
  await requestGold(page);
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  const thread = page.getByRole("log", { name: "Design chat" });
  await expect(thread.getByText("Applied changes to title.")).toBeVisible();
  await page.reload();
  const composer = page.getByRole("textbox", { name: "AI revision" });
  await composer.fill("Adjust the heading again.");
  await composer.press("Enter");
  await expect(thread.getByText("Change only the title to gold.", { exact: true })).toBeVisible();
  await expect(thread.getByText("Adjust the heading again.")).toBeVisible();
  await expect(composer).toHaveValue("");
});

test("initializes once, uploads a PNG, applies only title color and refreshes the saved scene", async ({ page }) => {
  const operations: string[] = [];
  page.on("request", (req) => {
    if (/upload-url|signature-put|finalize/.test(req.url())) operations.push(req.method());
  });
  await createSample(page);
  expect(operations).toEqual(["POST", "PUT", "POST"]);
  await layer(page, "signature").focus();
  await page.keyboard.press("ArrowRight");
  await layer(page, "title").click();
  await requestGold(page);
  await expect(page.getByText(/queued|running|succeeded/).last()).toBeVisible();
  await page.reload();
  await page.getByRole("button", { name: "Preview candidate" }).click();
  const original = await savedDraft(page);
  expect(original.revision).toBe(3);
  await expect(layer(page, "title").locator("text")).toHaveAttribute("fill", "#B8860B");
  await page.getByRole("button", { name: "Show original" }).click();
  await expect(layer(page, "title").locator("text")).toHaveAttribute("fill", "#172C45");
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByText("Saved · Revision 4")).toBeVisible();
  await page.reload();
  await expect(layer(page, "title").locator("text")).toHaveAttribute("fill", "#B8860B");
  const applied = await savedDraft(page);
  const title = original.scene.elements[0];
  if (title.kind !== "text") throw new Error("Missing title");
  title.style.color = "#B8860B";
  expect(applied.scene).toEqual(original.scene);
  expect(applied.scene.elements[2].boxMm[0]).toBe(121);
  expect(operations).toHaveLength(3);
});

test("serializes edits during a slow save, drag undo is one step and image resizing keeps its ratio", async ({ page }) => {
  await createSample(page);
  const signature = layer(page, "signature");
  const before = (await savedDraft(page)).scene.elements[2];
  const rect = (await signature.boundingBox())!;
  await page.mouse.move(rect.x + 12, rect.y + 10);
  await page.mouse.down();
  await page.mouse.move(rect.x + 50, rect.y + 25, { steps: 8 });
  await page.mouse.up();
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  await page.getByRole("button", { name: "Undo" }).click();
  await expect(page.getByText("Saved · Revision 4")).toBeVisible();
  expect((await savedDraft(page)).scene.elements[2]).toEqual(before);

  let unblock!: () => void;
  const gate = new Promise<void>((resolve) => { unblock = resolve; });
  await page.route("**/certificates/drafts/*", async (route) => {
    if (route.request().method() === "PUT") await gate;
    await route.continue();
  });
  await signature.focus();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByText(/Saving…/)).toBeVisible();
  await page.keyboard.press("ArrowRight");
  unblock();
  await expect(page.getByText("Saved · Revision 6")).toBeVisible();
  await page.getByLabel("Width (mm)").fill("114");
  await expect(page.getByText("Saved · Revision 7")).toBeVisible();
  expect((await savedDraft(page)).scene.elements[2].boxMm).toEqual([122, 151, 114, 36]);
});

test("an old candidate and a stale manual save cannot overwrite the second tab", async ({ page, context }) => {
  await createSample(page);
  await layer(page, "title").click();
  await requestGold(page);
  await expect(page.getByRole("button", { name: "Apply", exact: true })).toBeEnabled();
  const other = await context.newPage();
  await other.goto(page.url());
  await layer(other, "signature").focus();
  await other.keyboard.press("ArrowDown");
  await expect(other.getByText("Saved · Revision 3")).toBeVisible();
  const conflict = page.waitForResponse((response) => response.request().method() === "PUT" && response.status() === 409);
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await conflict;
  await page.getByRole("button", { name: "Load server version" }).click();
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  expect((await savedDraft(page)).scene.elements[2].boxMm[1]).toBe(152);
  await expect(page.getByRole("button", { name: "Apply", exact: true })).toBeDisabled();
  await layer(page, "title").focus();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByText("Saved · Revision 4")).toBeVisible();
  await layer(other, "name").focus();
  await other.keyboard.press("ArrowDown");
  await expect(other.getByText(/Your local work is still visible/)).toBeVisible();
  await expect(layer(other, "name")).toHaveAttribute("transform", "translate(35 93)");
  await other.getByRole("button", { name: "Load server version" }).click();
  await expect(layer(other, "name")).toHaveAttribute("transform", "translate(35 92)");
});

test("clarification resubmits with a new key, locked fields stay bound and discard makes no write", async ({ page }) => {
  await page.goto(origin + "/studio-preview?two");
  await expect(layer(page, "name")).toBeVisible();
  const original = await savedDraft(page);
  await layer(page, "name").focus();
  await page.keyboard.press("ArrowRight");
  await page.keyboard.press("Escape");
  const requests: { key: string; targets: string[] }[] = [];
  page.on("request", (req) => { if (req.url().endsWith("/ai-edits")) requests.push({ key: req.headers()["idempotency-key"], targets: req.postDataJSON().targetElementIds }); });
  await requestGold(page);
  await page.getByText("Which heading would you like to change?").waitFor();
  await page.getByRole("region", { name: "AI revision" }).getByRole("button", { name: "subtitle", exact: true }).click();
  await page.getByRole("button", { name: "Preview candidate" }).click();
  await expect(layer(page, "subtitle").locator("text")).toHaveAttribute("fill", "#B8860B");
  await page.getByRole("button", { name: "Discard" }).click();
  expect(await savedDraft(page)).toEqual(original);
  expect(requests.map((entry) => entry.targets)).toEqual([[], ["subtitle"]]);
  expect(requests[0].key).not.toBe(requests[1].key);
});

test("quota failure leaves manual title edits and field binding available", async ({ page }) => {
  await createSample(page);
  await page.route("**/ai-edits", (route) => route.fulfill({ status: 429, json: { detail: "AI quota exhausted." } }));
  await requestGold(page);
  await expect(page.getByRole("alert").filter({ hasText: "AI quota exhausted." })).toBeVisible();
  await layer(page, "title").click();
  await page.getByLabel("Text", { exact: true }).fill("Workshop certificate");
  await page.getByLabel("Size (pt)").fill("26");
  await page.getByLabel("Alignment").selectOption("left");
  await expect(page.getByText(/^Saved · Revision [3-9]/)).toBeVisible();
  await page.reload();
  await expect(layer(page, "title").locator("text")).toHaveText("Workshop certificate");
  await expect(layer(page, "name").locator("text")).toHaveText("Alex Morgan");
});

test("renews a broken private URL and preserves local edits through a failed save", async ({ page }) => {
  let imageReads = 0;
  await page.route("**/signature-read/*", async (route) => {
    if (++imageReads === 1) return route.fulfill({ status: 403 });
    await route.continue();
  });
  await createSample(page);
  await expect.poll(() => imageReads).toBe(2);
  await page.route("**/certificates/drafts/*", (route) => route.abort("failed"), { times: 1 });
  await layer(page, "signature").focus();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByText("Save failed · Revision 2")).toBeVisible();
  await page.keyboard.press("ArrowDown");
  await page.getByRole("alert").getByRole("button", { name: "Retry", exact: true }).click();
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  expect((await savedDraft(page)).scene.elements[2].boxMm).toEqual([121, 152, 57, 18]);
});

test("replays an interrupted AI submission after refresh and rejects its candidate after local edits", async ({ page }) => {
  await createSample(page);
  await layer(page, "title").click();
  const ids: string[] = [];
  page.on("request", (req) => { if (req.url().endsWith("/ai-edits")) ids.push(req.headers()["idempotency-key"]); });
  await page.route("**/ai-edits", async (route) => {
    const received = await route.fetch();
    expect(received.status()).toBe(202);
    await route.abort("failed");
  }, { times: 1 });
  await requestGold(page);
  await page.getByRole("button", { name: "Retry previous request" }).waitFor();
  await page.reload();
  await page.getByRole("button", { name: "Retry previous request" }).click();
  await page.getByRole("button", { name: "Preview candidate" }).waitFor();
  expect(ids).toEqual([ids[0], ids[0]]);
  await layer(page, "signature").focus();
  await page.keyboard.press("ArrowDown");
  await expect(page.getByRole("button", { name: "Apply", exact: true })).toBeDisabled();
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  await page.getByRole("button", { name: "Discard" }).click();
  expect((await savedDraft(page)).scene.elements[2].boxMm[1]).toBe(152);
});

test("hides the studio and skips draft requests without design permission", async ({ page }) => {
  await page.route("**/identity/permissions", (route) => route.fulfill({ json: [] }));
  const calls: string[] = [];
  page.on("request", (req) => { if (req.url().includes("/certificates/")) calls.push(req.url()); });
  await page.goto(origin + "/studio-preview");
  await expect(page.getByText("Certificate design permission is required.")).toBeVisible();
  await expect(page.getByRole("link", { name: "Certificate studio" })).toHaveCount(0);
  expect(calls).toEqual([]);
});

test("recovers the saved candidate when the Apply response is lost", async ({ page }) => {
  await createSample(page);
  await layer(page, "title").click();
  await requestGold(page);
  await page.getByRole("button", { name: "Preview candidate" }).click();
  await page.route("**/certificates/drafts/*", async (route) => {
    expect(route.request().postDataJSON().candidateId).toBeTruthy();
    expect((await route.fetch()).status()).toBe(200);
    await route.abort("failed");
  }, { times: 1 });
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByText("Save failed · Revision 2")).toBeVisible();
  await page.getByRole("alert").getByRole("button", { name: "Retry", exact: true }).click();
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  await expect(layer(page, "title").locator("text")).toHaveAttribute("fill", "#B8860B");
  expect((await savedDraft(page)).revision).toBe(3);
});
