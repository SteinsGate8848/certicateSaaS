import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { getFileDownloadUrl } from "@/api/files";
import type { BatchCommand, Preview } from "@/api/certificate-batches";
import { Button } from "@/components/ui/button";

export function PreviewPanel({ batchId, scope, previewId, validationId, explicitIds, selectedCount, disabled, onPreview }: {
  batchId: string; scope: string; previewId: string | null; validationId: string; explicitIds: string[];
  selectedCount: number; disabled: boolean; onPreview: (body: Extract<BatchCommand, { action: "previews" }>["body"]) => Promise<void>;
}) {
  const { t } = useTranslation("studio");
  const receipt: Preview | null = JSON.parse(sessionStorage.getItem(scope + ".preview." + previewId) ?? "null");
  const samples = receipt?.validationId === validationId && receipt.previewId === previewId ? receipt.samples : [];
  const [index, setIndex] = useState(0);
  const sample = samples[index];
  const file = useQuery({
    queryKey: ["batch-preview-file", scope, sample?.watermarkedPdfFileId], enabled: !!sample,
    queryFn: () => getFileDownloadUrl(sample.watermarkedPdfFileId, { inline: true }),
    staleTime: 0, refetchOnWindowFocus: "always",
    refetchInterval: (q) => q.state.data ? Math.max(1000, Date.parse(q.state.data.expiresAt) - q.state.dataUpdatedAt - 5000) : false,
  });
  const overSampleLimit = explicitIds.length > 20;
  const canPreviewSelected = !disabled && explicitIds.length > 0 && !overSampleLimit;
  const canQuote = !disabled && !!previewId && selectedCount > 0;
  return <section className="space-y-3 rounded-lg border bg-card p-5">
    <h2 className="text-lg font-semibold">{t("preview.title")}</h2>
    <div className="flex flex-wrap gap-2">
      <Button variant="outline" disabled={disabled} onClick={() => void onPreview({ validationId, strategy: "representative" })}>{t("preview.representative")}</Button>
      <Button variant="outline" disabled={!canPreviewSelected} onClick={() => void onPreview({ validationId, strategy: "selected", rowIds: explicitIds })}>{t("preview.selected")}</Button>
    </div>
    {overSampleLimit && <p>{t("preview.limit")}</p>}
    {!previewId && <p className="text-sm text-muted-foreground">{t("preview.required")}</p>}
    {previewId && !samples.length && <p>{t("preview.reopen")}</p>}
    {sample && <><label className="grid gap-1">{t("preview.sample")}
      <select className="rounded-md border bg-background p-2" value={index} onChange={(e) => setIndex(Number(e.target.value))}>
        {samples.map((s, i) => <option key={s.rowId} value={i}>{s.rowId} · {s.reason === "firstReady" || s.reason === "longestName" || s.reason === "selected" ? t(`preview.reason.${s.reason}`) : s.reason}</option>)}</select></label>
      {file.isPending && <p role="status">{t("loading")}</p>}
      {file.error && <p role="alert">{file.error.message} <Button variant="link" onClick={() => void file.refetch()}>{t("retry")}</Button></p>}
      {file.data && <><iframe title={t("preview.pdf")} src={file.data.url} className="h-[55vh] min-h-72 w-full rounded border" />
        <a className="underline" target="_blank" rel="noreferrer" href={file.data.url}>{t("preview.open")}</a></>}
    </>}
    {canQuote && <div><Button asChild><Link to={"/batches/" + encodeURIComponent(batchId) + "?quote=1"}>{t("quote.continue")}</Link></Button></div>}
  </section>;
}
