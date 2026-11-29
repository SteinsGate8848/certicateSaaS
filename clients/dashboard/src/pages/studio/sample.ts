import type { Draft, Scene, TextStyle } from "@/api/certificate-studio";

export const paperPresets = [
  { id: "a4-landscape", label: "paper.a4Landscape", widthMm: 297, heightMm: 210 },
  { id: "a4-portrait", label: "paper.a4Portrait", widthMm: 210, heightMm: 297 },
  { id: "letter-landscape", label: "paper.letterLandscape", widthMm: 279.4, heightMm: 215.9 },
  { id: "letter-portrait", label: "paper.letterPortrait", widthMm: 215.9, heightMm: 279.4 },
] as const;

/**
 * Builds the initial title, recipient field and signature for a newly created draft.
 * @param draft Blank draft returned by the API. Its page supplies the fallback dimensions.
 * @param fileAssetId Private signature already finalized for this draft.
 * @param presetId Paper format selected in the creating tab.
 * @returns A complete scene for the caller to save against the draft's revision.
 */
export function sampleScene(draft: Draft, fileAssetId: string, presetId?: string): Scene {
  const preset = paperPresets.find((item) => item.id === presetId);
  const { widthMm, heightMm } = preset ?? draft.scene.page;
  // The title and name keep side margins. The signature keeps its size and sits at the foot of the page.
  const signatureX = (widthMm - 57) / 2;
  const style: TextStyle = {
    fontId: "serif-v1", sizePt: 36, minSizePt: 18, color: "#172C45",
    align: "center", maxLines: 1, overflow: "shrink",
  };
  return {
    ...draft.scene,
    page: { ...draft.scene.page, widthMm, heightMm },
    fields: [{ key: "recipientName", label: "Recipient name", type: "text", required: true, sample: "Alex Morgan" }],
    elements: [
      { id: "title", kind: "text", locked: false, text: "Certificate of Completion", boxMm: [25, heightMm / 5, widthMm - 50, 24], style },
      { id: "name", kind: "field", locked: false, fieldKey: "recipientName", boxMm: [35, heightMm / 2 - 13, widthMm - 70, 24], style: { ...style, sizePt: 28 } },
      { id: "signature", kind: "image", role: "signature", locked: false, fileAssetId, boxMm: [signatureX, heightMm - 59, 57, 18], fit: "contain" },
    ],
  };
}

/** Draws the sample signature locally and returns a PNG file for the caller's private upload. */
export async function demoSignature(): Promise<File> {
  const canvas = document.createElement("canvas");
  canvas.width = 380;
  canvas.height = 120;
  const ink = canvas.getContext("2d")!;
  ink.strokeStyle = "#172C45";
  ink.lineWidth = 3.5;
  ink.lineCap = "round";
  ink.stroke(new Path2D("M12 88 C63 68 103 6 84 18 C50 39 18 116 69 85 Q150 33 107 46 Q68 79 100 77 Q132 52 122 68 Q126 80 151 60 Q135 86 167 68 Q187 59 207 64 Q247 69 285 48 M43 100 Q178 77 361 77"));
  const blob = await new Promise<Blob>((resolve, reject) => canvas.toBlob(
    (value) => value ? resolve(value) : reject(new Error("PNG encoding failed")), "image/png",
  ));
  return new File([blob], "demo-signature.png", { type: "image/png" });
}
