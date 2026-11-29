import { useEffect, useEffectEvent, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";
import { useAuth } from "@/auth/use-auth";
import { ApiRequestError } from "@/lib/api-client";
import { designPermission, readBatch, viewPermission } from "@/api/certificate-studio";
import { readBatchJob, readRoster, startBatchJob, type BatchCommand, type BatchJob } from "@/api/certificate-batches";
import { useStudioSubmit } from "./use-studio-submit";
import { RosterUpload, SampleTable } from "./roster-upload";
function JobProgress({ id, scope, onDone }: { id: string; scope: string; onDone: (job: BatchJob) => void }) {
  const { t } = useTranslation("studio");
  const job = useQuery({
    queryKey: ["batch-job", scope, id], queryFn: ({ signal }) => readBatchJob(id, signal),
    refetchInterval: (query) => {
      const state = query.state.data;
      if (!state || (state.status !== "queued" && state.status !== "running")) return false;
      return Math.max(250, state.pollAfterMs);
    },
  });
  const delivered = useRef(false);
  const finish = useEffectEvent(onDone);
  useEffect(() => {
    const state = job.data;
    if (!state || delivered.current || state.status === "running" || state.status === "queued") return;
    delivered.current = true;
    finish(state);
  }, [job.data]);
  if (job.error) return <p role="alert">{job.error.message} <Button variant="link" onClick={() => void job.refetch()}>{t("retry")}</Button></p>;
  return <p role="status">{t("batch.job", { status: job.data?.status ?? "queued", id })}</p>;
}

export function BatchPage() {
  const { user, permissionsHydrated } = useAuth();
  const { batchId } = useParams();
  const { t } = useTranslation("studio");
  if (!user || !permissionsHydrated) return <p role="status">{t("loading")}</p>;
  if (!batchId || !user.permissions.includes(viewPermission)) return <p role="alert">{t("templates.denied")}</p>;
  const scope = JSON.stringify(["batch", user.tenant, user.id, batchId]);
  return <Workspace key={scope} id={batchId} scope={scope} canEdit={user.permissions.includes(designPermission)} />;
}

function Workspace({ id, scope, canEdit }: { id: string; scope: string; canEdit: boolean }) {
  const { t } = useTranslation("studio");
  const batchKey = ["batch", scope];
  const batch = useQuery({ queryKey: batchKey, queryFn: () => readBatch(id), refetchOnWindowFocus: false });
  const detail = batch.data;
  const roster = useQuery({ queryKey: ["batch-roster", scope, detail?.importId, detail?.dataRevision], enabled: !!detail?.importId,
    queryFn: () => readRoster(id, detail!.importId!) });
  const write = useStudioSubmit<BatchCommand>(scope);
  const jobSlot = scope + ".job";
  const [localJob, setLocalJob] = useState(() => sessionStorage.getItem(jobSlot));
  const [finished, setFinished] = useState<string[]>([]);
  const [notice, setNotice] = useState("");
  const [conflict, setConflict] = useState(false);
  const [importLocked, setImportLocked] = useState(false);
  const jobs = [...new Set([localJob, ...(detail?.activeJobIds ?? [])])].filter((job): job is string => !!job && !finished.includes(job));
  const busy = write.pending || jobs.length > 0 || batch.isFetching;
  const disabled = !canEdit || busy || conflict;
  const locked = importLocked || ["locked", "issued", "exporting", "completed"].includes(detail?.status.toLowerCase() ?? "");
  const importSlot = scope + ".import." + detail?.importId;
  const revisionSlot = importSlot + "." + detail?.dataRevision;
  function rememberJob(jobId: string) {
    sessionStorage.setItem(jobSlot, jobId);
    setLocalJob(jobId);
  }
  function handleConflict(cause: unknown) {
    if (!(cause instanceof ApiRequestError) || cause.status !== 409) return;
    if (cause.problem?.code === "BATCH_IMPORT_LOCKED") setImportLocked(true);
    else setConflict(true);
  }
  async function start(command: BatchCommand) {
    setNotice("");
    await write.submit(command, async (request, key) => {
      try {
        const ref = await startBatchJob(id, request, key);
        sessionStorage.setItem(scope + ".source." + ref.jobId, revisionSlot);
        rememberJob(ref.jobId);
      } catch (cause) {
        handleConflict(cause);
        throw cause;
      }
    });
  }
  function complete(job: BatchJob) {
    const source = sessionStorage.getItem(scope + ".source." + job.jobId) ?? revisionSlot;
    if (job.error) setNotice(job.error.message);
    // A new roster owns new row IDs. Drop the previous roster's local receipts and selection.
    if (job.kind === "import" && job.result && (!detail?.importId || detail.importId === job.result.importId || source === revisionSlot)) {
      const prefixes = [".csv.", ".selection.", ".validation.", ".import."].map((suffix) => scope + suffix);
      for (const key of Object.keys(sessionStorage)) {
        if (prefixes.some((prefix) => key.startsWith(prefix))) sessionStorage.removeItem(key);
      }
    }
    setFinished((ids) => [...ids, job.jobId]);
    if (sessionStorage.getItem(jobSlot) === job.jobId) { sessionStorage.removeItem(jobSlot); setLocalJob(null); }
    sessionStorage.removeItem(scope + ".source." + job.jobId);
    void batch.refetch();
  }
  const loadErrors = [batch, ...(detail?.importId ? [roster] : [])].filter((q) => q.error);
  const imported = roster.data;
  return <main className="mx-auto w-full max-w-5xl space-y-5">
    <header className="space-y-2"><Link className="text-sm underline" to="/templates">{t("templates.title")}</Link>
      <h1 className="text-2xl font-semibold">{t("batch.prepare")}</h1>
      {detail && <><h2>{detail.name}</h2><p className="break-all text-sm text-muted-foreground">{t("batch.version", { id: detail.templateVersionId })}</p></>}
    </header>
    {loadErrors.map((q, i) => <p key={i} role="alert">{q.error?.message} <Button variant="link" onClick={() => void q.refetch()}>{t("retry")}</Button></p>)}
    {(!detail && !batch.error || detail?.importId && roster.isPending) && <p role="status">{t("loading")}</p>}
    {detail && jobs.map((job) => <JobProgress key={job} id={job} scope={scope} onDone={complete} />)}
    {write.error && <p role="alert">{write.error}</p>}
    {conflict && <p role="alert">{t("batch.conflict")} <Button variant="outline" onClick={() => void batch.refetch().then((result) => {
      if (result.isSuccess) { setConflict(false); write.clearError(); }
    })}>{t("reload")}</Button></p>}
    {notice && <p role="status">{notice}</p>}
    {detail && <RosterUpload key={detail.dataRevision} batch={detail} scope={scope} disabled={disabled} locked={locked}
      onImport={(fileAssetId) => start({ action: "imports", body: { fileAssetId, expectedDataRevision: detail.dataRevision } })} />}
    {imported && <section className="rounded-lg border bg-card p-5">
      <h2 className="text-lg font-semibold">{t("csv.summary", { count: imported.recordCount })}</h2>
      <SampleTable headers={imported.columns.map((c) => c.header)} samples={imported.samples.map((row) => imported.columns.map((c) => row.values[c.id] ?? ""))} />
    </section>}
  </main>;
}
