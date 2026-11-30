import { apiFetch } from "@/lib/api-client";
import type { PagedResponse } from "./catalog";
import type { Batch, JobRef } from "./certificate-studio";

export type Column = { id: string; header: string; letter: string };
export type SampleRow = { rowId: string; recordNumber: number; values: Record<string, string> };
export type Mapping = { fieldKey: string; columnId: string };
export const operators = ["equals", "notEquals", "isEmpty", "isNotEmpty"] as const;
export type Filter = { columnId: string; op: typeof operators[number]; value?: string };
export type Rules = { mapping: Mapping[]; filters: Filter[]; dateInputFormat: string };
export type Roster = {
  importId: string; dataRevision: number; columns: Column[]; recordCount: number; samples: SampleRow[];
  suggestedMappings: (Mapping & { reason?: string })[]; confirmedRules?: Rules;
};
export const rowStatuses = ["ready", "review", "blocked", "excluded"] as const;
export type RowStatus = typeof rowStatuses[number];
export type Counts = Record<RowStatus | "total", number>;
export type Row = SampleRow & { status: RowStatus; reasonCodes: string[] };
export type Issue = {
  issueId: string; scope: "cell" | "file" | "mapping"; severity: "warning" | "error"; code: string;
  message: string; suggestion?: string; rowId?: string | null; recordNumber?: number | null;
  sourceLineStart?: number | null; sourceLineEnd?: number | null; columnId?: string | null;
  columnLetter?: string | null; columnHeader?: string | null; fieldKey?: string | null; rawValue?: string | null;
};
export type Changes = { changes: { rowId: string; columnId: string; value: string }[]; acknowledgedIssueIds: string[] };
type Baseline = { importId: string; expectedDataRevision: number };
export type BatchCommand =
  | { action: "imports"; body: { fileAssetId: string; expectedDataRevision: number } }
  | { action: "filter-suggestions"; body: Baseline & { prompt: string } }
  | { action: "validations"; body: Baseline & Rules }
  | { action: "previews"; body: { validationId: string } & ({ strategy: "representative" } | { strategy: "selected"; rowIds: string[] }) };
export type Suggestion = { filters: Filter[]; explanation: string };
export type Validation = { validationId: string; dataRevision: number; counts: Counts };
export type Preview = { validationId: string; previewId: string; samples: { rowId: string; reason: string; watermarkedPdfFileId: string }[] };
export type ExportResult = { orderId: string; succeeded: number; failed: number; zipFileId: string | null };
type JobState = Omit<JobRef, "kind"> & { progress?: { completed: number; total: number } | null; error?: { code: string; message: string; retryable?: boolean } | null };
export type BatchJob = JobState & (
  | { kind: "import"; result?: { importId: string; dataRevision: number; recordCount: number } | null }
  | { kind: "filterSuggestion"; result?: Suggestion | null }
  | { kind: "validate"; result?: Validation | null }
  | { kind: "preview"; result?: Preview | null }
  | { kind: "export"; result?: ExportResult | null }
);
const base = "/api/v1/certificates";
const batchPath = (id: string) => base + "/batches/" + encodeURIComponent(id);
export type Selection = { all: boolean; ids: string[] };
export type QuoteSelection = { mode: "allReady" } | { mode: "selected"; rowIds: string[] };
export type Quote = {
  quoteId: string; validationId: string; previewId: string; selectedCount: number; billableCount: number;
  unitAmountMinor: number; totalAmountMinor: number; currency: string; expiresAt: string;
};
export type Order = {
  orderId: string; quoteId: string; status: string; currency: string; quotedAmountMinor: number;
  settledAmountMinor: number | null; adjustmentAmountMinor?: number; adjustmentStatus?: string; checkoutUrl: string | null;
};
export type IssuedRow = { rowId: string; status: string; pdfFileId: string | null; errorCode: string | null };
export function listBatches(pageNumber: number) {
  return apiFetch<PagedResponse<Batch>>(base + "/batches?pageSize=20&pageNumber=" + pageNumber);
}
export function readOrder(id: string, orderId: string) {
  return apiFetch<Order>(batchPath(id) + "/orders/" + encodeURIComponent(orderId));
}
export function listResults(id: string, orderId: string, pageNumber: number) {
  const query = new URLSearchParams({ orderId, pageSize: "20", pageNumber: String(pageNumber) });
  return apiFetch<PagedResponse<IssuedRow>>(batchPath(id) + "/results?" + query);
}
function post<T>(id: string, action: string, body: object, key: string) {
  return apiFetch<T>(batchPath(id) + "/" + action, { method: "POST", headers: { "Idempotency-Key": key }, body: JSON.stringify(body) });
}
export function requestQuote(id: string, body: { validationId: string; previewId: string; selection: QuoteSelection }, key: string) {
  return post<Quote>(id, "quotes", body, key);
}
export function createOrder(id: string, quoteId: string, key: string) {
  return post<Order>(id, "orders", { quoteId }, key);
}
export function startExport(id: string, body: { orderId: string; retryOfJobId?: string }, key: string) {
  return post<JobState>(id, "exports", body, key);
}
export function readRoster(id: string, importId: string) {
  return apiFetch<Roster>(batchPath(id) + "/imports/" + encodeURIComponent(importId));
}
export function startBatchJob(id: string, command: BatchCommand, key: string) {
  return post<JobState>(id, command.action, command.body, key);
}
export function readBatchJob(id: string, signal?: AbortSignal) {
  return apiFetch<BatchJob>(base + "/jobs/" + encodeURIComponent(id), { signal });
}
export function correctRoster(id: string, input: Baseline & Changes, key: string) {
  return apiFetch<{ importId: string; dataRevision: number; requiresValidation: boolean }>(batchPath(id) + "/data", {
    method: "PATCH", headers: { "Idempotency-Key": key }, body: JSON.stringify(input),
  });
}
export function listIssues(id: string, validationId: string, severity: Issue["severity"], page: number) {
  const query = new URLSearchParams({ validationId, severity, pageNumber: String(page), pageSize: "20" });
  return apiFetch<PagedResponse<Issue>>(batchPath(id) + "/issues?" + query);
}
export function listRows(id: string, validationId: string, status: RowStatus, page: number, pageSize = 20) {
  const query = new URLSearchParams({ validationId, status, pageNumber: String(page), pageSize: String(pageSize) });
  return apiFetch<PagedResponse<Row>>(batchPath(id) + "/rows?" + query);
}
