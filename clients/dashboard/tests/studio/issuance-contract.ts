import { randomUUID } from "node:crypto";
import type { IncomingMessage, ServerResponse } from "node:http";
import type { Batch } from "../../src/api/certificate-studio.ts";
import type { BatchJob, IssuedRow, Order, Quote, Row } from "../../src/api/certificate-batches.ts";
import { archive, certificatePdf } from "./issuance-files.ts";

type SavedOrder = { batch: Batch; order: Order; rows: Row[]; billable: Set<string>; results: IssuedRow[]; pdfs: Map<string, Buffer>; latest?: string };
type DeliveryJob = Extract<BatchJob, { kind: "preview" | "export" }>;
type FileStore = (bytes: Buffer, type: string, name: string) => string;

export function issuanceContract(batches: Map<string, Batch>, rowsFor: (batch: Batch) => Row[], file: FileStore) {
  const quotes = new Map<string, { quote: Quote; batchId: string; selection: Row[]; billable: Set<string> }>();
  const orders = new Map<string, SavedOrder>();
  const jobs = new Map<string, { job: DeliveryJob; batch: Batch; run: () => void; polls: number }>();
  const writes = new Map<string, { raw: string; value: unknown; status: number }>();
  const charged = new Set<string>();
  const scenarios = new Map<string, string>();
  function queue(batch: Batch, job: DeliveryJob, run: () => void) {
    batch.activeJobIds.push(job.jobId);
    jobs.set(job.jobId, { job, batch, run, polls: 0 });
    return { jobId: job.jobId, kind: job.kind, status: job.status, pollAfterMs: job.pollAfterMs };
  }
  function exportJob(saved: SavedOrder, retry: boolean) {
    const { order, batch } = saved;
    const ref: DeliveryJob = { jobId: randomUUID(), kind: "export", status: "queued", pollAfterMs: 350,
      progress: { completed: 0, total: saved.rows.length } };
    batch.latestExportJobId = saved.latest = ref.jobId;
    batch.latestExportOrderId = order.orderId;
    return queue(batch, ref, () => {
      const scenario = scenarios.get(batch.batchId);
      for (const [i, row] of saved.rows.entries()) {
        const entry = saved.results[i];
        if (entry.pdfFileId) continue;
        if (!retry && scenario !== "no-zip" && saved.rows.length >= 3 && i >= saved.rows.length - 2) {
          entry.status = "failed"; entry.errorCode = "STORAGE_TIMEOUT"; continue;
        }
        const bytes = certificatePdf(row.values.c1, false);
        entry.pdfFileId = file(bytes, "application/pdf", row.rowId + ".pdf");
        entry.status = "succeeded"; entry.errorCode = null;
        saved.pdfs.set(row.rowId, bytes);
        charged.add(batch.batchId + "/" + row.rowId);
      }
      const succeeded = saved.pdfs.size, failed = saved.rows.length - succeeded;
      const packed = [...saved.pdfs].map(([id, bytes]) => ({ name: id + ".pdf", bytes }));
      const zipFileId = packed.length && (scenario !== "no-zip" || retry) ? file(archive(packed), "application/zip", "certificates.zip") : null;
      ref.result = { orderId: order.orderId, succeeded, failed, zipFileId };
      if (!zipFileId && succeeded) ref.error = { code: "ZIP_FAILED", message: "Archive unavailable.", retryable: true };
      ref.status = failed || !zipFileId ? "partiallySucceeded" : "succeeded";
      ref.progress = { total: saved.rows.length, completed: saved.rows.length };
      if (!failed || scenario === "refund" || scenario === "release") {
        order.settledAmountMinor = saved.results.filter((r) => r.pdfFileId && saved.billable.has(r.rowId)).length * 10;
        order.adjustmentAmountMinor = order.quotedAmountMinor - order.settledAmountMinor;
        order.adjustmentStatus = failed ? scenario === "refund" ? "pending" : "completed" : "none";
        order.status = scenario === "refund" && failed ? "refundPending" : "settled";
      }
    });
  }
  function checkout(req: IncomingMessage, res: ServerResponse, url: URL) {
    if (!url.pathname.startsWith("/studio-preview/checkout/")) return false;
    const saved = orders.get(url.pathname.split("/").pop()!);
    if (!saved) { res.writeHead(404); res.end(); return true; }
    const back = "/batches/" + saved.batch.batchId + "?orderId=" + saved.order.orderId;
    if (req.method === "POST") {
      if (saved.order.status === "awaitingPayment") { saved.order.status = "authorized"; saved.order.checkoutUrl = null; exportJob(saved, false); }
      res.writeHead(303, { Location: back }); res.end(); return true;
    }
    res.writeHead(200, { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store" });
    res.end('<main><h1>Test checkout</h1><form method="post"><button>Confirm test payment</button></form><a href="' + back + '">Return without paying</a></main>');
    return true;
  }
  async function serve(req: IncomingMessage, res: ServerResponse, url: URL) {
    const [, kind, id, action, subId] = url.pathname.replace("/api/v1/certificates", "").split("/");
    function send(body: unknown, status = 200) {
      res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store" }); res.end(JSON.stringify(body)); return true;
    }
    function page<T>(items: T[]) {
      const n = Number(url.searchParams.get("pageNumber") ?? 1), size = Number(url.searchParams.get("pageSize") ?? 20);
      return send({ items: items.slice((n - 1) * size, n * size), pageNumber: n, pageSize: size, totalPages: Math.ceil(items.length / size), totalCount: items.length });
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
    if (!id && req.method === "GET") return page([...batches.values()].reverse());
    if (!["previews", "quotes", "orders", "exports", "results"].includes(action)) return false;
    const batch = batches.get(id);
    if (!batch) return send({}, 404);
    if (req.method === "GET") {
      const saved = orders.get(subId ?? url.searchParams.get("orderId") ?? "");
      if (!saved || saved.batch.batchId !== id) return send({}, 404);
      return action === "results" ? page(saved.results) : send(saved.order);
    }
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
    if (action === "quotes") {
      if (!batch.previewId || input.previewId !== batch.previewId) return send({ detail: "Generate a current preview." }, 409);
      const selection = input.selection.mode === "allReady" ? ready : ready.filter((r) => input.selection.rowIds.includes(r.rowId));
      if (!selection.length || input.selection.mode === "selected" && selection.length !== input.selection.rowIds.length) return send({}, 422);
      const billable = new Set(selection.filter((r) => !charged.has(id + "/" + r.rowId)).map((r) => r.rowId));
      const quote: Quote = { quoteId: randomUUID(), validationId: input.validationId, previewId: input.previewId, selectedCount: selection.length, billableCount: billable.size,
        unitAmountMinor: 10, totalAmountMinor: billable.size * 10, currency: "USD", expiresAt: new Date(Date.now() + 600000).toISOString() };
      quotes.set(quote.quoteId, { quote, batchId: id, selection: structuredClone(selection), billable });
      return accepted(quote, 201);
    }
    if (action === "orders") {
      const priced = quotes.get(input.quoteId);
      if (!priced || priced.batchId !== id || priced.quote.previewId !== batch.previewId || priced.quote.validationId !== batch.validationId || Date.parse(priced.quote.expiresAt) <= Date.now()) return send({ code: "QUOTE_EXPIRED", detail: "Request a new quote." }, 409);
      const overlap = [...orders.values()].find((s) => s.batch.batchId === id && ["awaitingPayment", "authorized"].includes(s.order.status) && s.rows.some((r) => priced.selection.some((v) => v.rowId === r.rowId)));
      if (overlap) return send({ code: "ORDER_OCCUPIED", detail: "These rows already belong to an order.", existingOrderId: overlap.order.orderId }, 409);
      const orderId = randomUUID(), paid = priced.billable.size > 0;
      const order: Order = { quoteId: input.quoteId, orderId, status: paid ? "awaitingPayment" : "authorized", quotedAmountMinor: priced.quote.totalAmountMinor,
        settledAmountMinor: null, adjustmentAmountMinor: 0, adjustmentStatus: "none", currency: priced.quote.currency, checkoutUrl: paid ? "/studio-preview/checkout/" + orderId : null };
      batch.orderId = orderId;
      orders.set(orderId, { batch, order, rows: priced.selection, billable: priced.billable, pdfs: new Map(), results: priced.selection.map((r) => ({ rowId: r.rowId, status: "pending", errorCode: null, pdfFileId: null })) });
      return accepted({ ...order }, 201);
    }
    if (action === "exports") {
      const saved = orders.get(input.orderId);
      if (!saved || saved.batch.batchId !== id) return send({}, 404);
      if (saved.latest && !input.retryOfJobId) return accepted(jobs.get(saved.latest)!.job, 202);
      const archiveOnly = !!input.retryOfJobId && jobs.get(input.retryOfJobId)?.job.error?.code === "ZIP_FAILED";
      if (!archiveOnly && saved.order.status !== "authorized") return send({ detail: "Order is not open for generation." }, 409);
      if (input.retryOfJobId && (saved.latest !== input.retryOfJobId || (!archiveOnly && !saved.results.some((r) => r.errorCode)))) return send({}, 409);
      return accepted(exportJob(saved, !!input.retryOfJobId), 202);
    }
    return send({}, 404);
  }
  return { scenarios, serve, checkout };
}
