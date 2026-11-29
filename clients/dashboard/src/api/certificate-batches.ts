import { apiFetch } from "@/lib/api-client";
import type { JobRef } from "./certificate-studio";

export type Column = { id: string; header: string; letter: string };
export type SampleRow = { rowId: string; recordNumber: number; values: Record<string, string> };
export type Mapping = { fieldKey: string; columnId: string };
export type Roster = {
  importId: string; dataRevision: number; columns: Column[]; recordCount: number; samples: SampleRow[];
  suggestedMappings: (Mapping & { reason?: string })[];
};
export type BatchCommand = { action: "imports"; body: { fileAssetId: string; expectedDataRevision: number } };
type JobState = Omit<JobRef, "kind"> & { error?: { code: string; message: string } | null };
export type BatchJob = JobState & (
  | { kind: "import"; result?: { importId: string; dataRevision: number; recordCount: number } | null }
);
const base = "/api/v1/certificates";
const batchPath = (id: string) => base + "/batches/" + encodeURIComponent(id);
export function readRoster(id: string, importId: string) {
  return apiFetch<Roster>(batchPath(id) + "/imports/" + encodeURIComponent(importId));
}
export function startBatchJob(id: string, command: BatchCommand, key: string) {
  return apiFetch<JobState>(batchPath(id) + "/" + command.action, {
    method: "POST", headers: { "Idempotency-Key": key }, body: JSON.stringify(command.body),
  });
}
export function readBatchJob(id: string, signal?: AbortSignal) {
  return apiFetch<BatchJob>(base + "/jobs/" + encodeURIComponent(id), { signal });
}
