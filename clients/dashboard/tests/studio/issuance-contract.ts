import { randomUUID } from "node:crypto";
import type { IncomingMessage, ServerResponse } from "node:http";
import type { Batch } from "../../src/api/certificate-studio.ts";
import type { BatchJob, Row } from "../../src/api/certificate-batches.ts";
import { certificatePdf } from "./issuance-files.ts";

type DeliveryJob = Extract<BatchJob, { kind: "preview" }>;
type FileStore = (bytes: Buffer, type: string, name: string) => string;

export function issuanceContract(batches: Map<string, Batch>, rowsFor: (batch: Batch) => Row[], file: FileStore) {
  const jobs = new Map<string, { job: DeliveryJob; batch: Batch; run: () => void; polls: number }>();
  const writes = new Map<string, { raw: string; value: unknown; status: number }>();
  const scenarios = new Map<string, string>();
  function queue(batch: Batch, job: DeliveryJob, run: () => void) {
    batch.activeJobIds.push(job.jobId);
    jobs.set(job.jobId, { job, batch, run, polls: 0 });
    return { jobId: job.jobId, kind: job.kind, status: job.status, pollAfterMs: job.pollAfterMs };
  }
  async function serve(req: IncomingMessage, res: ServerResponse, url: URL) {
    const [, kind, id, action] = url.pathname.replace("/api/v1/certificates", "").split("/");
    function send(body: unknown, status = 200) {
      res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store" }); res.end(JSON.stringify(body)); return true;
    }
    const active = kind === "jobs" && jobs.get(id);
    if (active) {
      if (active.job.status === "queued" || active.job.status === "running") {
        if (++active.polls < 3) active.job.status = "running";
        else { active.job.status = "succeeded"; active.run(); active.batch.activeJobIds = active.batch.activeJobIds.filter((j) => j !== id); }
      }
      return send(active.job);
    }
    if (kind !== "batches") return false;
    if (!["previews"].includes(action)) return false;
    const batch = batches.get(id);
    if (!batch) return send({}, 404);
    const chunks: Buffer[] = [];
    for await (const chunk of req) chunks.push(Buffer.from(chunk));
    const raw = Buffer.concat(chunks).toString(), input = JSON.parse(raw);
    const key = req.headers["idempotency-key"];
    if (!key || req.method !== "POST") return send({}, 400);
    const slot = url.pathname + key;
    const prior = writes.get(slot);
    if (prior) return prior.raw === raw ? send(prior.value, prior.status) : send({}, 409);
    function accepted(value: unknown, status: number) { writes.set(slot, { raw, value, status }); return send(value, status); }
    if (input.validationId && input.validationId !== batch.validationId) return send({ detail: "Validate the current roster." }, 409);
    const rows = rowsFor(batch), ready = rows.filter((r) => r.status === "ready");
    if (action === "previews") {
      const samples = input.strategy === "selected" ? rows.filter((r) => ["ready", "review"].includes(r.status) && input.rowIds.includes(r.rowId))
        : [...new Set([ready[0], [...ready].sort((a, b) => b.values.c1.length - a.values.c1.length)[0]])].filter(Boolean);
      if (!samples.length || input.strategy === "selected" && samples.length !== input.rowIds.length) return send({}, 422);
      const ref: DeliveryJob = { jobId: randomUUID(), kind: "preview", status: "queued", pollAfterMs: 300 };
      return accepted(queue(batch, ref, () => {
        if (batch.validationId !== input.validationId) { ref.status = "failed"; ref.error = { code: "STALE", message: "Roster changed." }; return; }
        batch.previewId = randomUUID();
        ref.result = { previewId: batch.previewId, validationId: input.validationId, samples: samples.map((r, i) => ({ rowId: r.rowId,
          reason: input.strategy === "selected" ? "selected" : i ? "longestName" : "firstReady",
          watermarkedPdfFileId: file(certificatePdf(r.values.c1, true), "application/pdf", r.rowId + "-sample.pdf") })) };
      }), 202);
    }
    return send({}, 404);
  }
  return { scenarios, serve };
}
