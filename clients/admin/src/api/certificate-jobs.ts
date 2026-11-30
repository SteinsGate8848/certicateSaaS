import { apiFetch } from "@/lib/api-client";

const BASE = "/api/v1/ops/certificates/jobs";

export type JobLookup = { field: "jobId" | "orderId"; id: string };

export type OperationsJob = {
  jobId: string | null;
  kind: string;
  orderId: string | null;
  tenantId: string;
  status: string;
  failed?: number | null;
  succeeded?: number | null;
  currency?: string | null;
  quotedAmountMinor?: number | null;
  settledAmountMinor?: number | null;
  adjustmentAmountMinor?: number | null;
  orderStatus: string | null;
  errorCode?: string | null;
  retryable?: boolean;
};

export function findCertificateJobs({ field, id }: JobLookup, signal: AbortSignal) {
  const query = new URLSearchParams({ [field]: id });
  return apiFetch<{ items: OperationsJob[] }>(`${BASE}?${query}`, { signal });
}

export type RetryRequest = { jobId: string; reason: string; key: string };
export function retryCertificateJob({ jobId, reason, key }: RetryRequest) {
  return apiFetch<{ jobId: string; status: string; pollAfterMs: number }>(
    `${BASE}/${encodeURIComponent(jobId)}/retry`,
    { method: "POST", headers: { "Idempotency-Key": key }, body: JSON.stringify({ reason }) },
  );
}
