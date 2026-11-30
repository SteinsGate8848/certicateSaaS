import { useEffect, useEffectEvent, useRef, useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { getFileDownloadUrl } from "@/api/files";
import type { Batch } from "@/api/certificate-studio";
import { listResults, startExport, type Order } from "@/api/certificate-batches";
import { Button } from "@/components/ui/button";
import { useBatchJob } from "./use-batch-job";
import { useStudioSubmit } from "./use-studio-submit";

function Download({ id, label }: { id: string; label: string }) {
  const download = useMutation({
    mutationFn: (fileId: string) => getFileDownloadUrl(fileId),
    onSuccess: ({ url }) => {
      const link = document.createElement("a");
      link.href = url;
      link.download = "";
      link.rel = "noreferrer";
      document.body.append(link); link.click(); link.remove();
    },
  });
  return <><Button size="sm" variant="outline" disabled={download.isPending} onClick={() => download.mutate(id)}>{label}</Button>
    {download.error && <span role="alert">{download.error.message}</span>}</>;
}

export function BatchExports({ batch, scope, order, canEdit, refresh }: {
  batch: Batch; scope: string; order: Order; canEdit: boolean; refresh: () => void;
}) {
  const { t } = useTranslation("studio");
  const client = useQueryClient();
  const [page, setPage] = useState(1);
  const orderId = order.orderId;
  const jobSlot = scope + ".exportJob." + orderId;
  const [recoveredJob, setRecoveredJob] = useState(() => sessionStorage.getItem(jobSlot));
  const latestForOrder = (batch.latestExportOrderId ?? batch.orderId) === orderId ? batch.latestExportJobId : null;
  const jobId = latestForOrder ?? recoveredJob;
  useEffect(() => {
    if (latestForOrder) sessionStorage.setItem(jobSlot, latestForOrder);
  }, [jobSlot, latestForOrder]);
  const job = useBatchJob(scope, jobId);
  const state = job.data?.kind === "export" ? job.data : undefined;
  const result = state?.result?.orderId === orderId ? state.result : null;
  const running = !!jobId && (!state || state.status === "queued" || state.status === "running");
  const showRows = !!jobId || ["settled", "refundPending", "refunded"].includes(order.status);
  const results = useQuery({ queryKey: ["batch-results", scope, orderId, page], queryFn: () => listResults(batch.batchId, orderId, page),
    enabled: showRows, placeholderData: keepPreviousData, refetchInterval: running ? 2500 : false });
  const lastFinished = useRef("");
  const finish = useEffectEvent(() => {
    void client.invalidateQueries({ queryKey: ["batch-results", scope, orderId] });
    refresh();
  });
  useEffect(() => {
    if (!state || running || lastFinished.current === state.jobId) return;
    lastFinished.current = state.jobId;
    finish();
  }, [state, running]);
  const write = useStudioSubmit<{ orderId: string; retryOfJobId?: string }>(scope + ".export");
  const authorized = order.status === "authorized";
  const canStart = canEdit && authorized && !write.pending && !jobId;
  const technicalFailure = state?.error?.retryable !== false && ((result?.failed ?? 0) > 0 || state?.error?.retryable === true);
  const archiveOnly = state?.error?.code === "ZIP_FAILED" && !!result?.succeeded && !result.failed && !result.zipFileId;
  const canRetry = canEdit && !running && !write.pending && !!jobId && (archiveOnly || authorized && technicalFailure);
  const closed = ["settled", "refundPending", "refunded", "cancelled", "expired"].includes(order.status);
  const canGoBack = page > 1 && !results.isFetching;
  const canGoNext = page < (results.data?.totalPages ?? 0) && !results.isFetching;
  function generate(input: { orderId: string; retryOfJobId?: string }) {
    void write.submit(input, async (body, key) => {
      try {
        const ref = await startExport(batch.batchId, body, key);
        sessionStorage.setItem(jobSlot, ref.jobId);
        setRecoveredJob(ref.jobId);
        // An older order's receipt must not replace the newest delivery pointer in B2.
        if (batch.orderId === orderId || batch.latestExportOrderId === orderId) {
          client.setQueryData<Batch>(["batch", scope], (old) => old && { ...old, latestExportJobId: ref.jobId, latestExportOrderId: orderId });
        }
      } finally { refresh(); }
    });
  }
  if (!authorized && !showRows) return null;
  return <section className="space-y-3 rounded-lg border bg-card p-5"><h2 className="text-lg font-semibold">{t("export.title")}</h2>
    {authorized && !jobId && <Button disabled={!canStart} onClick={() => generate({ orderId })}>{t("export.start")}</Button>}
    {showRows && !jobId && canEdit && <Button variant="outline" disabled={write.pending} onClick={() => generate({ orderId })}>{t("export.recover")}</Button>}
    {write.error && <p role="alert">{write.error}</p>}
    {job.error && <p role="alert">{job.error.message} <Button variant="link" onClick={() => void job.refetch()}>{t("retry")}</Button></p>}
    {jobId && <p className="break-all" role="status">{t("batch.job", { status: state?.status ?? "…", id: jobId })}</p>}
    {running && state?.progress && <div><progress max={state.progress.total || 1} value={state.progress.completed} /> {state.progress.completed} / {state.progress.total}</div>}
    {state?.error && <p role="alert">{state.error.message}</p>}
    {result && <p>{t("export.counts", { succeeded: result.succeeded, failed: result.failed })}</p>}
    {result?.zipFileId && <Download id={result.zipFileId} label={t("export.zip")} />}
    {result && !result.zipFileId && result.succeeded > 0 && <p>{t("export.noZip")}</p>}
    {canRetry && <Button variant="outline" onClick={() => generate({ orderId, retryOfJobId: jobId! })}>{t(archiveOnly ? "export.retryZip" : "export.retry")}</Button>}
    {closed && !!result?.failed && <p>{t("export.closed")}</p>}
    {showRows && results.isPending && <p role="status">{t("loading")}</p>}
    {results.error && <p role="alert">{results.error.message} <Button variant="link" onClick={() => void results.refetch()}>{t("retry")}</Button></p>}
    {results.data && (results.data.items.length ? <div className="overflow-x-auto"><table className="w-full text-left text-sm">
      <thead><tr><th>{t("review.record")}</th><th>{t("export.status")}</th><th>{t("review.reason")}</th><th>{t("export.file")}</th></tr></thead>
      <tbody>{results.data.items.map((r) => <tr key={r.rowId} className="border-t">
        <td className="py-2">{r.rowId}</td><td>{r.status}</td><td>{r.errorCode ?? "—"}</td>
        <td>{r.pdfFileId && <Download id={r.pdfFileId} label={t("export.pdf", { id: r.rowId })} />}</td>
      </tr>)}</tbody></table></div> : <p>{t("export.empty")}</p>)}
    {(results.data?.totalPages ?? 0) > 1 && <div className="flex items-center gap-2">
      <Button variant="outline" disabled={!canGoBack} onClick={() => setPage(page - 1)}>{t("templates.previous")}</Button>
      {t("templates.page", { page: results.data?.pageNumber, total: results.data?.totalPages })}
      <Button variant="outline" disabled={!canGoNext} onClick={() => setPage(page + 1)}>{t("templates.next")}</Button></div>}
  </section>;
}
