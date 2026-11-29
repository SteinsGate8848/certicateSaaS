import { apiFetch } from "@/lib/api-client";

export const designPermission = "Permissions.Certificates.Drafts.Design";
export type BoxMm = [number, number, number, number];
export type TextStyle = {
  fontId: string;
  sizePt: number;
  minSizePt: number;
  color: string;
  align: "left" | "center" | "right";
  maxLines: number;
  overflow: "error" | "shrink";
};
type ElementGeometry = { id: string; locked: boolean; boxMm: BoxMm };
export type SceneElement = ElementGeometry & (
  | { kind: "text"; text: string; style: TextStyle }
  | { kind: "field"; fieldKey: string; style: TextStyle }
  | { kind: "image"; role: "background" | "signature" | "logo"; fileAssetId: string; fit: "contain" | "cover" }
);
export type Scene = {
  schemaVersion: 1;
  page: { widthMm: number; heightMm: number; backgroundColor: string };
  fields: { key: string; label: string; type: "date" | "text"; required: boolean; sample: string; displayFormat?: string }[];
  elements: SceneElement[];
};
export type Draft = { draftId: string; revision: number; scene: Scene; fromTemplateVersionId: string | null };
export type Proposal = { outcome?: "proposal"; warning?: string | null; candidateId: string; baseRevision: number; changedElementIds: string[]; scene: Scene };
export type RevisionRequest = { mode: "generate" | "revise"; backgroundOnly?: boolean; baseRevision: number; prompt: string; targetElementIds: string[]; referenceFileIds: string[] };
export type JobRef = { jobId: string; kind: "aiEdit"; status: "queued" | "running" | "succeeded" | "partiallySucceeded" | "failed"; pollAfterMs: number };
export type EditJob = JobRef & {
  progress?: { total: number; completed: number } | null;
  result?: Proposal | { outcome: "needsClarification"; question: string; elementIds: string[] } | null;
  error?: { code: string; message: string; retryable: boolean } | null;
};
const base = "/api/v1/certificates";
const draftPath = (id: string) => base + "/drafts/" + encodeURIComponent(id);

export function createDraft(key: string) {
  return apiFetch<Draft>(base + "/drafts", { method: "POST", headers: { "Idempotency-Key": key }, body: "{}" });
}
export function readDraft(id: string) {
  return apiFetch<Draft>(draftPath(id));
}
export function saveDraft(id: string, expectedRevision: number, scene: Scene, candidateId?: string) {
  return apiFetch<Draft>(draftPath(id), { method: "PUT", body: JSON.stringify({ expectedRevision, scene, candidateId }) });
}
export function reviseDraft(id: string, request: RevisionRequest, key: string) {
  return apiFetch<JobRef>(draftPath(id) + "/ai-edits", {
    method: "POST", headers: { "Idempotency-Key": key }, body: JSON.stringify(request),
  });
}
export function readEditJob(id: string, signal?: AbortSignal) {
  return apiFetch<EditJob>(base + "/jobs/" + encodeURIComponent(id), { signal });
}
