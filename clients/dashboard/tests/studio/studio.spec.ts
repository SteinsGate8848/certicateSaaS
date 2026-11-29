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
  // The first PUT is still pending. Undo and redo must operate on the latest local move.
  await page.getByRole("button", { name: "Undo", exact: true }).click();
  await expect(signature).toHaveAttribute("transform", "translate(121 151)");
  await page.getByRole("button", { name: "Redo", exact: true }).click();
  await expect(signature).toHaveAttribute("transform", "translate(122 151)");
  unblock();
  await expect(page.getByText("Saved · Revision 6")).toBeVisible();
  await page.getByLabel("Width (mm)").fill("114");
  await expect(page.getByText("Saved · Revision 7")).toBeVisible();
  expect((await savedDraft(page)).scene.elements[2].boxMm).toEqual([122, 151, 114, 36]);
});

test("history shortcuts share the buttons' history, preserve text undo and save the redone scene", async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(navigator, "platform", { value: "Win32" }));
  await createSample(page);
  const undo = page.getByRole("button", { name: "Undo", exact: true });
  const redo = page.getByRole("button", { name: "Redo", exact: true });
  const signature = layer(page, "signature");
  await expect(undo).toBeDisabled();
  await expect(redo).toBeDisabled();
  await expect(redo).toHaveAttribute("aria-keyshortcuts", "Control+Y Control+Shift+Z");

  await signature.press("ArrowRight");
  await signature.press("ArrowDown");
  await signature.press("Control+z");
  await expect(signature).toHaveAttribute("transform", "translate(121 151)");
  await undo.click();
  await expect(signature).toHaveAttribute("transform", "translate(120 151)");
  await redo.click();
  await page.keyboard.press("Control+y");
  await expect(signature).toHaveAttribute("transform", "translate(121 152)");
  await expect(redo).toBeDisabled();

  const prompt = page.getByRole("textbox", { name: "AI revision" });
  await prompt.pressSequentially("g");
  await prompt.press("Control+z");
  await expect(prompt).toHaveValue("");
  await prompt.press("Control+y");
  await expect(prompt).toHaveValue("g");
  await expect(signature).toHaveAttribute("transform", "translate(121 152)");

  await layer(page, "title").click();
  const title = page.getByLabel("Text", { exact: true });
  const originalTitle = await title.inputValue();
  await title.press("End");
  await title.pressSequentially("!");
  await title.press("Control+z");
  await expect(title).toHaveValue(originalTitle);
  await expect(signature).toHaveAttribute("transform", "translate(121 152)");

  await signature.press("ArrowRight");
  await signature.press("Control+z");
  await signature.press("Control+Shift+z");
  await expect(signature).toHaveAttribute("transform", "translate(122 152)");
  await expect.poll(async () => (await savedDraft(page)).scene.elements[2].boxMm.slice(0, 2)).toEqual([122, 152]);
  await signature.press("Control+z");
  await signature.press("ArrowLeft");
  await expect(redo).toBeDisabled();
  await expect.poll(async () => (await savedDraft(page)).scene.elements[2].boxMm.slice(0, 2)).toEqual([120, 152]);
  await page.reload();
  await expect(signature).toHaveAttribute("transform", "translate(120 152)");
  await expect(undo).toBeDisabled();
  await expect(redo).toBeDisabled();
});

test("Command shortcuts undo and redo on the canvas and respect candidate preview", async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(navigator, "platform", { value: "MacIntel" }));
  await createSample(page);
  const signature = layer(page, "signature");
  const undo = page.getByRole("button", { name: "Undo", exact: true });
  const redo = page.getByRole("button", { name: "Redo", exact: true });
  await expect(undo).toHaveAttribute("aria-keyshortcuts", "Meta+Z");
  await expect(redo).toHaveAttribute("aria-keyshortcuts", "Meta+Shift+Z");
  await signature.press("ArrowDown");
  await signature.press("Meta+z");
  await expect(signature).toHaveAttribute("transform", "translate(120 151)");
  await signature.press("Meta+Shift+z");
  await expect(signature).toHaveAttribute("transform", "translate(120 152)");

  await layer(page, "title").click();
  await requestGold(page);
  await page.getByRole("button", { name: "Preview candidate" }).click();
  await expect(undo).toBeDisabled();
  await signature.press("Meta+z");
  await page.getByRole("button", { name: "Discard" }).click();
  await expect(signature).toHaveAttribute("transform", "translate(120 152)");
  await expect(undo).toBeEnabled();
  await expect(redo).toBeDisabled();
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


const png = { name: "reference.png", mimeType: "image/png",
  buffer: Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aYXsAAAAASUVORK5CYII=", "base64") };

test("creation reuses the POST key after a lost response, reload and double click", async ({ page }) => {
  await page.goto(origin + "/studio-preview");
  await page.getByLabel("Paper format").selectOption("letter-portrait");
  const requests: string[] = [];
  page.on("request", (req) => { if (req.url().endsWith("/certificates/drafts")) requests.push(req.headers()["idempotency-key"]); });
  let createdId = "";
  await page.route("**/certificates/drafts", async (route) => {
    createdId = (await (await route.fetch()).json()).draftId;
    await route.abort("failed");
  }, { times: 1 });
  const create = page.getByRole("button", { name: "Create draft" });
  await create.evaluate((button: HTMLButtonElement) => { button.click(); button.click(); });
  await expect(page.getByRole("main").getByRole("alert")).toBeVisible();
  await page.reload();
  await create.click();
  await expect(page.getByText("Saved · Revision 2")).toBeVisible();
  const draft = await savedDraft(page);
  expect(draft.draftId).toBe(createdId);
  expect(draft.scene.page.widthMm).toBe(215.9);
  expect(requests).toEqual([requests[0], requests[0]]);
});

test("generation submits finalized selected references, recovers a partial layout and replaces private assets", async ({ page }) => {
  await createSample(page);
  await page.getByLabel("Design action").selectOption("generate");
  const refs: string[][] = [];
  page.on("request", (req) => { if (req.url().endsWith("/ai-edits")) refs.push(req.postDataJSON().referenceFileIds); });
  const generate = page.getByRole("button", { name: "Generate template", exact: true });
  const composer = page.getByRole("textbox", { name: "AI revision" });
  await composer.fill("Gold workshop certificate with plain fallback.");
  await page.getByLabel("Paper format").selectOption("letter-landscape");
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  let finish!: () => void;
  const gate = new Promise<void>((resolve) => { finish = resolve; });
  await page.route("**/finalize", async (route) => { await gate; await route.continue(); }, { times: 1 });
  await page.getByLabel("Reference image").setInputFiles(png);
  await expect(generate).toBeDisabled();
  finish();
  await expect(page.getByLabel("reference.png")).toBeChecked();
  await generate.click();
  await page.getByRole("button", { name: "Keep layout and retry background" }).click();
  await expect(page.getByText("Saved · Revision 4")).toBeVisible();
  const layout = (await savedDraft(page)).scene;
  expect(layout.page.widthMm).toBe(279.4);
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByText("Saved · Revision 5")).toBeVisible();
  const decorated = (await savedDraft(page)).scene;
  expect(decorated.elements.filter((item) => item.id !== "background")).toEqual(layout.elements);
  expect(decorated.fields).toEqual(layout.fields);
  expect(decorated.elements[0]).toMatchObject({ role: "background", locked: true });
  expect(refs[0]).toHaveLength(1);
  expect(refs[1]).toEqual(refs[0]);
  await page.getByRole("button", { name: "Remove", exact: true }).click();
  await composer.fill("Design a new certificate without references.");
  await generate.click();
  await page.getByRole("button", { name: "Preview candidate" }).click();
  await page.getByRole("button", { name: "Discard" }).click();
  expect(refs[2]).toEqual([]);
  await layer(page, "signature").click();
  await page.getByLabel("Replace signature").setInputFiles(png);
  await expect(page.getByText("Saved · Revision 6")).toBeVisible();
  const signature = (await savedDraft(page)).scene.elements.find((item) => item.id === "signature");
  expect(signature).not.toEqual(layout.elements.find((item) => item.id === "signature"));
  await layer(page, "signature").press("Escape");
  await page.getByLabel("Add logo").setInputFiles(png);
  await expect(page.getByText("Saved · Revision 7")).toBeVisible();
  await page.getByLabel("Replace logo").setInputFiles(png);
  await expect(page.getByText("Saved · Revision 8")).toBeVisible();
  const beforeRetry = await savedDraft(page);
  await page.getByRole("button", { name: "Unlock and regenerate background" }).click();
  await expect(page.getByText("Saved · Revision 9")).toBeVisible();
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByText("Saved · Revision 10")).toBeVisible();
  const afterRetry = await savedDraft(page);
  expect(afterRetry.scene.elements.filter((item) => item.id !== "background")).toEqual(beforeRetry.scene.elements.filter((item) => item.id !== "background"));
  expect(afterRetry.scene.elements[0]).toMatchObject({ role: "background", locked: true });
});

test("publishing, copying and batch creation keep the exact version across lost replies and conflicting publishes", async ({ page, context }) => {
  test.setTimeout(90000);
  await createSample(page);
  const draftUrl = page.url();
  const title = "November workshop";
  async function openPublish(p: Page) {
    await p.getByText("Publish template", { exact: true }).click();
  }
  await openPublish(page);
  await page.getByLabel("Template name", { exact: true }).fill(title);
  let v1 = "";
  const publishKeys: string[] = [];
  page.on("request", (req) => { if (req.url().endsWith("/publish")) publishKeys.push(req.headers()["idempotency-key"]); });
  await page.route("**/publish", async (route) => {
    v1 = (await (await route.fetch()).json()).templateVersionId;
    await route.abort("failed");
  }, { times: 1 });
  await page.getByRole("button", { name: "Publish first version" }).click();
  await expect(page.locator("details [role=alert]")).toBeVisible();
  await page.reload();
  await openPublish(page);
  await page.getByRole("button", { name: "Publish first version" }).click();
  const v1Link = page.getByRole("link", { name: "Version 1", exact: true });
  await expect(v1Link).toHaveAttribute("href", new RegExp(v1 + "$"));
  expect(publishKeys).toEqual([publishKeys[0], publishKeys[0]]);
  const versionUrl = origin + await v1Link.getAttribute("href");
  const batchPage = await context.newPage();
  await batchPage.goto(versionUrl);
  await batchPage.getByRole("button", { name: "Use template" }).click();
  await expect(batchPage.getByText("Template version · " + v1)).toBeVisible();
  const other = await context.newPage();
  await other.goto(versionUrl);
  await other.getByRole("button", { name: "Edit a copy" }).click();
  await expect(other.getByText("Saved · Revision 1")).toBeVisible();
  const oldCopy = await savedDraft(other);
  expect(oldCopy.fromTemplateVersionId).toBe(v1);
  expect(oldCopy.draftId).not.toBe(draftUrl.split("/").pop());
  await layer(other, "title").click();
  await other.getByLabel("Text", { exact: true }).fill("Edited independent draft");
  await expect(other.getByText("Saved · Revision 2")).toBeVisible();
  await page.getByRole("button", { name: "Publish new version" }).click();
  await expect(page.getByRole("link", { name: "Version 2", exact: true })).toBeVisible();
  await batchPage.reload();
  await expect(batchPage.getByText("Template version · " + v1)).toBeVisible();
  await openPublish(other);
  await other.getByRole("button", { name: "Publish new version" }).click();
  await expect(other.getByText(/Another version was published/)).toBeVisible();
  expect((await savedDraft(other)).scene.elements[0]).toMatchObject({ text: "Edited independent draft" });
  await other.getByRole("button", { name: "Save a copy" }).click();
  await expect(other.getByRole("link", { name: "Version 1", exact: true })).not.toHaveAttribute("href", new RegExp(v1 + "$"));
  await page.goto(origin + "/templates");
  await page.getByLabel("Template name search").fill("no such certificate");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.getByText("No templates match this name.")).toBeVisible();
  await page.getByLabel("Template name search").fill(title);
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await page.getByRole("main").getByRole("link", { name: /November workshop.*Version 2/ }).click();
  await page.getByRole("link", { name: "Version 1", exact: true }).click();
  let batchId = "";
  const batchKeys: string[] = [];
  page.on("request", (req) => { if (req.url().endsWith("/batches")) batchKeys.push(req.headers()["idempotency-key"]); });
  await page.route("**/certificates/batches", async (route) => {
    const batch = await (await route.fetch()).json();
    expect(batch.templateVersionId).toBe(v1);
    batchId = batch.batchId;
    await route.abort("failed");
  }, { times: 1 });
  const useTemplate = page.getByRole("button", { name: "Use template" });
  await useTemplate.evaluate((button: HTMLButtonElement) => { button.click(); button.click(); });
  await expect(page.getByRole("main").getByRole("alert")).toBeVisible();
  await page.reload();
  await useTemplate.click();
  await expect(page).toHaveURL(origin + "/batches/" + batchId + "/prepare");
  await page.reload();
  await expect(page.getByText("Template version · " + v1)).toBeVisible();
  expect(batchKeys).toEqual([batchKeys[0], batchKeys[0]]);
});

test("reconciles acknowledged file and draft writes after the connection drops", async ({ page }) => {
  await createSample(page);
  let reservations = 0;
  let saves = 0;
  page.on("request", (req) => {
    if (req.url().endsWith("/upload-url")) reservations++;
    if (req.method() === "PUT" && req.url().includes("/certificates/drafts/")) saves++;
  });
  await layer(page, "signature").click();
  await page.route("**/finalize", async (route) => {
    expect((await route.fetch()).ok()).toBeTruthy();
    await route.abort("failed");
  }, { times: 1 });
  const file = page.getByLabel("Replace signature");
  await file.setInputFiles(png);
  await expect(page.getByRole("region", { name: "Properties" }).getByRole("alert")).toBeVisible();
  await page.route("**/certificates/drafts/*", async (route) => {
    expect((await route.fetch()).ok()).toBeTruthy();
    await route.abort("failed");
  }, { times: 1 });
  await file.setInputFiles(png);
  await expect(page.getByText("Save failed · Revision 2")).toBeVisible();
  const retry = page.getByRole("alert").getByRole("button", { name: "Retry", exact: true });
  await page.context().setOffline(true);
  const interrupted = page.waitForEvent("requestfailed", (request) => request.method() === "GET" && request.url().includes("/certificates/drafts/"));
  await retry.click();
  await interrupted;
  await page.context().setOffline(false);
  await retry.click();
  await expect(page.getByText("Saved · Revision 3")).toBeVisible();
  expect(reservations).toBe(1);
  expect(saves).toBe(1);
});

test("the library keeps its current results while the next page is loading", async ({ page }) => {
  await page.goto(origin + "/studio-preview");
  let release!: () => void;
  const gate = new Promise<void>((resolve) => { release = resolve; });
  await page.route("**/certificates/templates?**", async (route) => {
    const pageNumber = Number(new URL(route.request().url()).searchParams.get("pageNumber"));
    if (pageNumber === 2) await gate;
    const item = { templateId: "t" + pageNumber, name: "Asset page " + pageNumber, latestVersionId: "v" + pageNumber,
      versionNumber: 1, thumbnailFileId: null, updatedAt: "2026-11-29T09:00:00Z" };
    await route.fulfill({ json: { items: [item], pageNumber, pageSize: 20, totalPages: 2, totalCount: 21 } });
  });
  await page.goto(origin + "/templates");
  await page.getByRole("button", { name: "Next" }).click();
  await expect(page.getByText("Asset page 1", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Next" })).toBeDisabled();
  release();
  await expect(page.getByText("Asset page 2", { exact: true })).toBeVisible();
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
