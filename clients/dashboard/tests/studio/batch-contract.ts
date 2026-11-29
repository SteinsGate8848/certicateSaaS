import { randomUUID } from "node:crypto";
import type { IncomingMessage, ServerResponse } from "node:http";
import type { Batch } from "../../src/api/certificate-studio.ts";
import type { BatchJob, Column, Roster, SampleRow } from "../../src/api/certificate-batches.ts";
import { columnLetter, csvRecords } from "../../src/pages/studio/roster-csv.ts";

export function emptyBatch(templateVersionId: string, name: string): Batch {
  return { batchId: randomUUID(), name, templateVersionId, status: "preparing", dataRevision: 0, importId: null,
    validationId: null, previewId: null, orderId: null, latestExportJobId: null, activeJobIds: [] };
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

type SourceRow = SampleRow & { start: number; end: number };
type Import = { roster: Roster; rows: SourceRow[] };
function parse(buffer: Buffer): Import {
  const iter = csvRecords(new TextDecoder("utf-8", { fatal: true }).decode(buffer));
  const header = iter.next();
  if (header.done) throw new Error("Missing CSV header.");
  const columns: Column[] = header.value.values.map((name, i) => ({ id: "c" + (i + 1), header: name, letter: columnLetter(i) }));
  const rows = Array.from(iter, ({ values, start, end }, i): SourceRow => ({
    rowId: "r" + (i + 1), recordNumber: i + 1, start, end, values: Object.fromEntries(columns.map((c, n) => [c.id, values[n] ?? ""])),
  }));
  if (!rows.length) throw new Error("Missing CSV records.");
  const name = columns.find((c) => c.header === "Full Name");
  return { roster: { importId: randomUUID(), dataRevision: 0, recordCount: rows.length, columns, samples: [],
    suggestedMappings: name ? [{ fieldKey: "recipientName", columnId: name.id, reason: "Full Name matches the recipient field." }] : [],
  }, rows };
}

export function batchContract(batches: Map<string, Batch>, csv: (file: string, owner: string) => Buffer | null) {
  const rosters = new Map<string, Import>();
  const jobs = new Map<string, { batch: Batch; job: BatchJob; execute: () => void; polls: number }>();
  const intents = new Map<string, { raw: string; result: unknown; status: number }>();
  return async function serve(req: IncomingMessage, res: ServerResponse, url: URL): Promise<boolean> {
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
      if (action === "imports" && parts[3] === batch.importId) return send({ ...data.roster, dataRevision: batch.dataRevision, samples: data.rows.slice(0, 5) });
      return send({}, 404);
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
    } else return send({}, 404);
    jobs.set(job.jobId, { batch, job, execute, polls: 0 });
    batch.activeJobIds.push(job.jobId);
    const ref = { ...job };
    intents.set(intentKey, { raw, result: ref, status: 202 });
    return send(ref, 202);
  };
}
