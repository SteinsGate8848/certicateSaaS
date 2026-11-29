import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";
import { describeUploadError } from "@/hooks/use-file-upload";
import type { Batch } from "@/api/certificate-studio";
import { getFileMetadata } from "@/api/files";
import { columnLetter, previewCsv } from "./roster-csv";
import { useCertificateUpload } from "./use-certificate-upload";

export function SampleTable({ headers, samples }: { headers: string[]; samples: string[][] }) {
  const { t } = useTranslation("studio");
  return <div className="overflow-x-auto"><table className="w-full text-left text-sm">
    <caption className="sr-only">{t("csv.sample")}</caption>
    <thead><tr>{headers.map((name, i) => <th key={i} scope="col" className="border-b p-2">{columnLetter(i)} · {name}</th>)}</tr></thead>
    <tbody>{samples.map((row, i) => <tr key={i}>{headers.map((_, col) =>
      <td key={col} className="max-w-80 whitespace-pre-wrap break-words border-b p-2 align-top">{row[col]}</td>)}</tr>)}</tbody>
  </table></div>;
}
type Picked = { file: File; preview: ReturnType<typeof previewCsv> };
type Uploaded = { fileAssetId: string; name: string; clean: boolean };

export function RosterUpload({ batch, scope, disabled, locked, onImport }: {
  batch: Batch; scope: string; disabled: boolean; locked: boolean; onImport: (fileAssetId: string) => Promise<void>;
}) {
  const { t } = useTranslation("studio");
  const { t: common } = useTranslation("common");
  const storageKey = scope + ".csv." + batch.dataRevision;
  const [uploaded, setUploaded] = useState<Uploaded | null>(() => JSON.parse(sessionStorage.getItem(storageKey) ?? "null"));
  const [picked, setPicked] = useState<Picked | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [confirmed, setConfirmed] = useState(false);
  const running = useRef(false);
  const { upload, progress } = useCertificateUpload(scope, batch.batchId, "csv");

  const canChoose = !disabled && !locked && !busy;
  const canUpload = canChoose && (!!picked || !!uploaded) && (!batch.importId || confirmed);
  async function select(file: File) {
    if (running.current) return;
    running.current = true;
    setBusy(true);
    setError("");
    setPicked(null);
    setConfirmed(false);
    setUploaded(null);
    sessionStorage.removeItem(storageKey);
    try {
      if (!file.name.toLowerCase().endsWith(".csv")) throw new Error(t("csv.extension"));
      if (file.size > 5 * 1024 * 1024) throw new Error(t("csv.size"));
      const bytes = await file.arrayBuffer();
      let text: string;
      try { text = new TextDecoder("utf-8", { fatal: true }).decode(bytes); }
      catch { throw new Error(t("csv.encoding")); }
      const preview = previewCsv(text);
      // Windows may label a CSV as an Excel workbook. Preserve its bytes and send the contracted MIME type.
      setPicked({ preview, file: new File([file], file.name, { type: "text/csv", lastModified: file.lastModified }) });
    } catch (cause) {
      const message = cause instanceof Error ? cause.message : String(cause);
      switch (message) {
        case "csv.quotes": case "csv.empty": case "csv.encoding": case "csv.width": case "csv.columns": setError(t(message)); break;
        default: setError(message);
      }
    } finally { running.current = false; setBusy(false); }
  }
  async function importFile() {
    if (!canUpload || running.current) return;
    running.current = true;
    setBusy(true);
    setError("");
    try {
      let asset = uploaded;
      if (!asset && picked) {
        const file = await upload(picked.file);
        asset = { fileAssetId: file.id, name: picked.file.name, clean: file.status === "Available" && file.scanStatus === 1 };
        sessionStorage.setItem(storageKey, JSON.stringify(asset));
        setUploaded(asset);
      }
      if (!asset) return;
      if (!asset.clean) {
        const file = await getFileMetadata(asset.fileAssetId);
        if (file.status !== "Available" || file.scanStatus !== 1) { setError(t("csv.scan")); return; }
        asset = { ...asset, clean: true };
        sessionStorage.setItem(storageKey, JSON.stringify(asset));
        setUploaded(asset);
      }
      await onImport(asset.fileAssetId);
    } catch (cause) { setError(describeUploadError(cause, common)); }
    finally { running.current = false; setBusy(false); }
  }
  return <section id="upload" className="space-y-3 rounded-lg border bg-card p-5">
    <h2 className="text-lg font-semibold">{t("csv.title")}</h2>
    {locked && <p role="status">{t("csv.locked")}</p>}
    <label className="grid gap-1 text-sm">{t("csv.choose")}
      <input type="file" accept=".csv,text/csv" disabled={!canChoose} onChange={(event) => {
        const file = event.target.files?.[0];
        event.target.value = "";
        if (file) void select(file);
      }} />
    </label>
    {picked && <><p>{t("csv.local", { name: picked.file.name, count: picked.preview.count })}</p>
      <SampleTable headers={picked.preview.headers} samples={picked.preview.samples} /></>}
    {uploaded && <p role="status">{t("csv.uploaded", { name: uploaded.name })}</p>}
    {batch.importId && <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={confirmed} disabled={!canChoose}
      onChange={(event) => setConfirmed(event.target.checked)} />{t("csv.replace")}</label>}
    <Button disabled={!canUpload} onClick={() => void importFile()}>{t(uploaded ? "csv.resume" : "csv.import")}</Button>
    {busy && progress?.status === "uploading" && <p role="status">{t("asset.uploading", { percent: progress.percent })}</p>}
    {error && <p role="alert">{error}</p>}
  </section>;
}
