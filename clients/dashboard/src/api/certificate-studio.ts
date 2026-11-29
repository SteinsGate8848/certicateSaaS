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
const base = "/api/v1/certificates";
const draftPath = (id: string) => base + "/drafts/" + encodeURIComponent(id);

export function createDraft(key: string) {
  return apiFetch<Draft>(base + "/drafts", { method: "POST", headers: { "Idempotency-Key": key }, body: "{}" });
}
export function readDraft(id: string) {
  return apiFetch<Draft>(draftPath(id));
}
export function saveDraft(id: string, expectedRevision: number, scene: Scene) {
  return apiFetch<Draft>(draftPath(id), { method: "PUT", body: JSON.stringify({ expectedRevision, scene }) });
}
