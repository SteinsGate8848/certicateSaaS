import { issuanceContract } from "./issuance-contract.ts";
import { randomUUID } from "node:crypto";
import type { IncomingMessage, ServerResponse } from "node:http";
import type { Batch, Scene } from "../../src/api/certificate-studio.ts";
import type { BatchJob, Changes, Column, Filter, Issue, Roster, Row, Rules } from "../../src/api/certificate-batches.ts";
import { columnLetter, csvRecords } from "../../src/pages/studio/roster-csv.ts";

export function emptyBatch(templateVersionId: string, name: string): Batch {
  return { batchId: randomUUID(), name, templateVersionId, status: "preparing", dataRevision: 0, importId: null,
    validationId: null, previewId: null, orderId: null, latestExportJobId: null, latestExportOrderId: null, createdAt: new Date().toISOString(), activeJobIds: [] };
}
export function sampleCsv() {
  const lines = ["Full Name,Attendance,Notes,Notes"];
  for (let i = 1; i <= 100; i++) {
    let name = "Participant " + i;
    if (i >= 8 && i <= 11) name = "";
    if (i === 12 || i === 13) name = "Shared Name";
    const notes = i === 15 ? '"Quoted, with ""marks""\nand a second line"' : "Workshop";
    lines.push([name, i > 98 ? "Absent" : "Present", notes, i].join(","));
  }
  return "\ufeff" + lines.join("\r\n");
}

type SourceRow = Row & { start: number; end: number };
type Import = { roster: Roster; rows: SourceRow[]; rules?: Rules; acknowledged: Set<string>; issues: Issue[] };
function parse(buffer: Buffer): Import {
  const iter = csvRecords(new TextDecoder("utf-8", { fatal: true }).decode(buffer));
  const header = iter.next();
  if (header.done) throw new Error("Missing CSV header.");
  const columns: Column[] = header.value.values.map((name, i) => ({ id: "c" + (i + 1), header: name, letter: columnLetter(i) }));
  const rows = Array.from(iter, ({ values, start, end }, i): SourceRow => ({
    rowId: "r" + (i + 1), recordNumber: i + 1, start, end, values: Object.fromEntries(columns.map((c, n) => [c.id, values[n] ?? ""])),
    status: "ready", reasonCodes: [],
  }));
  if (!rows.length) throw new Error("Missing CSV records.");
  const name = columns.find((c) => c.header === "Full Name");
  return { roster: { importId: randomUUID(), dataRevision: 0, recordCount: rows.length, columns, samples: [],
    suggestedMappings: name ? [{ fieldKey: "recipientName", columnId: name.id, reason: "Full Name matches the recipient field." }] : [],
  }, rows, issues: [], acknowledged: new Set() };
}

function matches(row: Row, { columnId, op, value }: Filter) {
  const actual = row.values[columnId];
  switch (op) {
    case "equals": return actual === value;
    case "notEquals": return actual !== value;
    case "isEmpty": return !actual;
    case "isNotEmpty": return !!actual;
  }
}

function validate(data: Import, rules: Rules, fields: Scene["fields"]) {
  const counts = { total: data.rows.length, ready: 0, review: 0, blocked: 0, excluded: 0 };
  data.issues = [];
  const eligible = data.rows.filter((row) => rules.filters.every((filter) => matches(row, filter)));
  const names = new Map<string, number>();
  const nameColumn = rules.mapping.find((m) => m.fieldKey === "recipientName")?.columnId;
  if (nameColumn) for (const row of eligible) {
    const name = row.values[nameColumn];
    names.set(name, (names.get(name) ?? 0) + 1);
  }
  const eligibleIds = new Set(eligible.map((row) => row.rowId));
  for (const row of data.rows) {
    const issues: Issue[] = [];
    if (eligibleIds.has(row.rowId)) for (const map of rules.mapping) {
      const col = data.roster.columns.find((c) => c.id === map.columnId)!;
      const field = fields.find((f) => f.key === map.fieldKey)!;
      const rawValue = row.values[col.id];
      const missing = field.required && !rawValue.trim();
      const duplicate = field.key === "recipientName" && (names.get(rawValue) ?? 0) > 1;
      if (!missing && !duplicate) continue;
      const code = missing ? "REQUIRED_VALUE_MISSING" : "DUPLICATE_NAME";
      const issueId = [row.rowId, col.id, code].join("-");
      if (!missing && data.acknowledged.has(issueId)) continue;
      issues.push({ issueId, scope: "cell", severity: missing ? "error" : "warning", code, rowId: row.rowId, recordNumber: row.recordNumber,
        sourceLineStart: row.start, sourceLineEnd: row.end, columnId: col.id, columnLetter: col.letter, columnHeader: col.header, fieldKey: field.key, rawValue,
        message: missing ? field.label + " is required." : "This name occurs more than once.", suggestion: missing ? "Enter the name as it should appear." : "Check the original roster before confirming." });
    }
    row.status = !eligibleIds.has(row.rowId) ? "excluded" : issues.some((i) => i.severity === "error") ? "blocked" : issues.length ? "review" : "ready";
    row.reasonCodes = row.status === "excluded" ? ["FILTER_NOT_MATCHED"] : issues.map((i) => i.code);
    data.issues.push(...issues);
    counts[row.status]++;
  }
  return counts;
}

export function batchContract(batches: Map<string, Batch>, csv: (file: string, owner: string) => Buffer | null, fields: (version: string) => Scene["fields"], file: (bytes: Buffer, type: string, name: string) => string) {
  const rosters = new Map<string, Import>();
  const jobs = new Map<string, { batch: Batch; job: BatchJob; execute: () => void; polls: number }>();
  const intents = new Map<string, { raw: string; result: unknown; status: number }>();
  const delivery = issuanceContract(batches, (batch) => rosters.get(batch.importId ?? "")?.rows ?? [], file);
  function seedReviewed(batch: Batch, scenario: string) {
    const data = parse(Buffer.from(sampleCsv()));
    data.rules = { mapping: [{ fieldKey: "recipientName", columnId: "c1" }], filters: [{ columnId: "c2", op: "equals", value: "Present" }], dateInputFormat: "yyyy-MM-dd" };
    validate(data, data.rules, fields(batch.templateVersionId));
    rosters.set(data.roster.importId, data);
    Object.assign(batch, { validationId: randomUUID(), importId: data.roster.importId, dataRevision: 2 });
    delivery.scenarios.set(batch.batchId, scenario);
  }
  async function serve(req: IncomingMessage, res: ServerResponse, url: URL): Promise<boolean> {
    if (await delivery.serve(req, res, url)) return true;
    const path = url.pathname.replace("/api/v1/certificates/", "");
    const parts = path.split("/");
    function send(body: unknown, status = 200) {
      res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store" });
      res.end(JSON.stringify(body));
      return true;
    }
    const active = parts[0] === "jobs" && jobs.get(parts[1]);
    if (active) {
      if (active.job.status === "queued" || active.job.status === "running") {
        if (++active.polls < 3) active.job.status = "running";
        else {
          try { active.execute(); active.job.status = "succeeded"; }
          catch (cause) { active.job.status = "failed"; active.job.error = { code: "BATCH_TASK_FAILED", message: String(cause) }; }
          active.batch.activeJobIds = active.batch.activeJobIds.filter((id) => id !== active.job.jobId);
        }
      }
      return send(active.job);
    }
    if (parts[0] !== "batches" || !parts[1]) return false;
    const batch = batches.get(parts[1]);
    if (!batch) return send({}, 404);
    const action = parts[2];
    const data = batch.importId ? rosters.get(batch.importId) : undefined;
    if (req.method === "GET") {
      if (!action) return send(batch);
      if (!data) return send({}, 404);
      if (action === "imports" && parts[3] === batch.importId) return send({ ...data.roster, confirmedRules: data.rules, dataRevision: batch.dataRevision, samples: data.rows.slice(0, 5) });
      if (!batch.validationId || url.searchParams.get("validationId") !== batch.validationId) return send({}, 409);
      const items = action === "issues" ? data.issues.filter((i) => i.severity === url.searchParams.get("severity")) : data.rows.filter((r) => r.status === url.searchParams.get("status"));
      const pageNumber = Number(url.searchParams.get("pageNumber"));
      const pageSize = Number(url.searchParams.get("pageSize"));
      return send({ items: items.slice((pageNumber - 1) * pageSize, pageNumber * pageSize), pageNumber, pageSize, totalCount: items.length,
        totalPages: Math.ceil(items.length / pageSize), hasNext: items.length > pageNumber * pageSize, hasPrevious: pageNumber > 1 });
    }
    const key = req.headers["idempotency-key"];
    if (typeof key !== "string") return send({}, 400);
    const chunks: Buffer[] = [];
    for await (const chunk of req) chunks.push(Buffer.from(chunk));
    const raw = Buffer.concat(chunks).toString();
    const intentKey = url.pathname + key;
    const prior = intents.get(intentKey);
    if (prior) return prior.raw === raw ? send(prior.result, prior.status) : send({}, 409);
    const input = JSON.parse(raw);
    if (input.expectedDataRevision !== batch.dataRevision || batch.activeJobIds.length) return send({ detail: "Reload the current roster revision." }, 409);
    if (input.importId && input.importId !== batch.importId) return send({}, 409);
    if (action === "data" && data && req.method === "PATCH") {
      const patch: Changes = input;
      for (const edit of patch.changes) {
        const row = data.rows.find((r) => r.rowId === edit.rowId);
        if (!row || !(edit.columnId in row.values)) return send({}, 422);
        row.values[edit.columnId] = edit.value;
      }
      for (const id of patch.acknowledgedIssueIds) data.acknowledged.add(id);
      batch.validationId = null;
      batch.previewId = null;
      const result = { importId: batch.importId, dataRevision: ++batch.dataRevision, requiresValidation: true };
      intents.set(intentKey, { raw, result, status: 200 });
      return send(result);
    }
    const common = { jobId: randomUUID(), status: "queued" as const, pollAfterMs: 300 };
    let job: BatchJob;
    let execute: () => void;
    if (action === "imports") {
      if (batch.orderId || batch.latestExportJobId) return send({ detail: "A locked order or issued certificate prevents replacement." }, 409);
      const buffer = csv(input.fileAssetId, batch.batchId);
      if (!buffer) return send({}, 422);
      const imported: BatchJob = { ...common, kind: "import" };
      job = imported;
      execute = () => {
        const next = parse(buffer);
        batch.importId = next.roster.importId;
        batch.validationId = null;
        batch.previewId = null;
        rosters.set(batch.importId, next);
        imported.result = { importId: batch.importId, dataRevision: ++batch.dataRevision, recordCount: next.rows.length };
      };
    } else if (action === "filter-suggestions" && data) {
      const suggested: BatchJob = { ...common, kind: "filterSuggestion" };
      job = suggested;
      execute = () => {
        const col = data.roster.columns.find((c) => c.header === "Attendance");
        if (!col) throw new Error("Choose the filter column manually.");
        suggested.result = { filters: [{ columnId: col.id, op: "equals", value: "Present" }], explanation: "Keep rows where Attendance is Present." };
      };
    } else if (action === "validations" && data) {
      const checked: BatchJob = { ...common, kind: "validate" };
      job = checked;
      execute = () => {
        const rules = { mapping: input.mapping, filters: input.filters, dateInputFormat: input.dateInputFormat };
        if (JSON.stringify(rules) !== JSON.stringify(data.rules)) batch.dataRevision++;
        data.rules = rules;
        batch.previewId = null;
        batch.validationId = randomUUID();
        checked.result = { validationId: batch.validationId, dataRevision: batch.dataRevision, counts: validate(data, rules, fields(batch.templateVersionId)) };
      };
    } else return send({}, 404);
    jobs.set(job.jobId, { batch, job, execute, polls: 0 });
    batch.activeJobIds.push(job.jobId);
    const ref = { ...job };
    intents.set(intentKey, { raw, result: ref, status: 202 });
    return send(ref, 202);
  }
  return { serve, checkout: delivery.checkout, seedReviewed };
}
