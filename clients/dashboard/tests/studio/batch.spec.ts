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

test("100 records, editable suggestion, physical line correction, acknowledgement and ready selection", async ({ page }) => {
  test.setTimeout(70000);
  const validations: Record<string, unknown>[] = [];
  const patches: Record<string, unknown>[] = [];
  page.on("request", (req) => {
    if (req.url().endsWith("/validations")) validations.push(req.postDataJSON());
    if (req.method() === "PATCH") patches.push(req.postDataJSON());
  });
  await importSample(page);
  const field = page.getByRole("combobox", { name: "Recipient name" });
  await expect(field.getByRole("option", { name: "C · Notes" })).toHaveCount(1);
  await expect(field.getByRole("option", { name: "D · Notes" })).toHaveCount(1);
  await field.selectOption("");
  await page.getByRole("button", { name: "Confirm rules and validate" }).click();
  await expect(field).toBeFocused();
  await field.selectOption("c1");
  await page.getByLabel("Describe which records to keep").fill("Only people marked present");
  await page.getByRole("button", { name: "Suggest filters" }).click();
  await expect(page.getByText("Keep rows where Attendance is Present.")).toBeVisible();
  expect(validations).toHaveLength(0);
  await page.getByRole("button", { name: "Use these conditions" }).click();
  await expect(page.getByLabel("Column for condition 1")).toHaveValue("c2");
  await page.getByRole("button", { name: "Confirm rules and validate" }).click();
  await page.getByRole("link", { name: "View validation results" }).click();
  expect(validations[0]).toMatchObject({ mapping: [{ fieldKey: "recipientName", columnId: "c1" }], dateInputFormat: "yyyy-MM-dd", filters: [{ columnId: "c2", op: "equals", value: "Present" }] });
  for (const label of ["Ready · 92", "Needs review · 2", "Blocked · 4", "Excluded · 2"]) {
    await expect(page.getByRole("button", { name: label, exact: true })).toBeVisible();
  }
  await page.getByRole("button", { name: "Select all ready records" }).click();
  await expect(page.getByText("Selected for export · 92")).toBeVisible();
  await page.getByRole("button", { name: "Next", exact: true }).click();
  await expect(page.getByText("Participant 27", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Excluded · 2" }).click();
  await expect(page.getByRole("cell", { name: "FILTER_NOT_MATCHED" })).toHaveCount(2);
  await expect(page.getByRole("checkbox")).toHaveCount(0);
  await page.getByRole("button", { name: "Source line 9 · A · Full Name", exact: true }).click();
  await expect(page.getByText("Original value · (empty)")).toBeVisible();
  await page.getByLabel("Corrected value").fill("Corrected Participant");
  await page.getByRole("button", { name: "Save and revalidate" }).click();
  await expect(page.getByRole("button", { name: "Ready · 93", exact: true })).toBeVisible();
  await expect(page.getByText("Selected for export · 0")).toBeVisible();
  expect(patches[0]).toMatchObject({ expectedDataRevision: 2, changes: [{ rowId: "r8", columnId: "c1", value: "Corrected Participant" }] });
  await page.getByLabel("Issue severity").selectOption("warning");
  await page.getByRole("button", { name: "Source line 13 · A · Full Name" }).click();
  await page.getByRole("button", { name: "Confirm warning and revalidate" }).click();
  await expect(page.getByRole("button", { name: "Ready · 94", exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Needs review · 1", exact: true })).toBeVisible();
  expect(patches[1]).toMatchObject({ changes: [], acknowledgedIssueIds: ["r12-c1-DUPLICATE_NAME"] });
  await page.reload();
  await expect(page.getByRole("button", { name: "Ready · 94", exact: true })).toBeVisible();
});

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
  const field = page.getByRole("combobox", { name: "Recipient name" });
  await expect(field).toHaveValue("");
  await field.selectOption("c1");
  await choose(page, sampleCsv());
  await expect(page.getByRole("button", { name: "Upload and import" })).toBeDisabled();
  await page.getByRole("checkbox", { name: /Replace the roster/ }).check();
  await page.getByRole("button", { name: "Upload and import" }).click();
  await expect(page.getByText("Imported roster · 100 records")).toBeVisible();
});

test("server conflict preserves edits, and file, mapping and multiline issues lead to the right source", async ({ page }) => {
  test.setTimeout(50000);
  await importSample(page);
  const format = page.getByLabel("CSV date format");
  await format.selectOption("dd/MM/yyyy");
  await page.route("**/batches/*/validations", (route) => route.fulfill({ status: 409, json: { code: "DATA_REVISION_CONFLICT", detail: "Revision changed." } }), { times: 1 });
  await page.getByRole("button", { name: "Confirm rules and validate" }).click();
  await expect(page.getByText("The batch changed.", { exact: false })).toBeVisible();
  await expect(format).toHaveValue("dd/MM/yyyy");
  await page.getByRole("button", { name: "Load server version" }).click();
  await page.getByRole("button", { name: "Confirm rules and validate" }).click();
  await page.route("**/batches/*/issues?**", (route) => route.fulfill({ json: {
    items: [{ issueId: "file", scope: "file", message: "File encoding needs attention.", severity: "error", code: "CSV_UNREADABLE" },
      { issueId: "mapping", scope: "mapping", message: "Check this mapping.", severity: "error", code: "FIELD_UNMAPPED", fieldKey: "recipientName" },
      { issueId: "multiline", scope: "cell", message: "Check the source entry.", severity: "error", code: "CELL_FORMAT", rowId: "r15", columnId: "c3",
        fieldKey: "notes", recordNumber: 15, sourceLineStart: 16, sourceLineEnd: 17, columnLetter: "C", columnHeader: "Notes", rawValue: "First\nSecond" }],
    pageNumber: 1, pageSize: 20, totalCount: 3, totalPages: 1,
  } }));
  await page.getByRole("link", { name: "View validation results" }).click();
  await page.getByRole("button", { name: "Source line 16–17 · C · Notes" }).click();
  await expect(page.getByLabel("Corrected value")).toHaveValue("First\nSecond");
  const fileLink = page.getByRole("link", { name: "Choose a UTF-8 CSV file" });
  await expect(fileLink).toHaveAttribute("href", /prepare#upload$/);
  await page.getByRole("link", { name: "Field mapping" }).click();
  await expect(page).toHaveURL(/prepare#mapping$/);
  await expect(format).toHaveValue("dd/MM/yyyy");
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
    await expect(viewer.getByRole("button", { name: "Confirm rules and validate" })).toBeDisabled();
    await expect(viewer.getByText("Imported roster · 100 records")).toBeVisible();
  } finally { await viewer.close(); }
});
