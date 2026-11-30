import { useEffect, useEffectEvent, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useLocation, useMatch, useParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";
import { useAuth } from "@/auth/use-auth";
import { ApiRequestError } from "@/lib/api-client";
import { designPermission, readBatch, readVersion, viewPermission, type Batch } from "@/api/certificate-studio";
import { correctRoster, readRoster, rowStatuses, startBatchJob, type BatchCommand, type BatchJob, type Changes, type Rules, type Suggestion, type Validation } from "@/api/certificate-batches";
import { useStudioSubmit } from "./use-studio-submit";
import { RosterUpload } from "./roster-upload";
import { RosterRules } from "./roster-rules";
import { RosterReview } from "./roster-review";
import { useBatchJob } from "./use-batch-job";

function stored<T>(key: string): T | undefined {
  const raw = sessionStorage.getItem(key);
  return raw ? JSON.parse(raw) as T : undefined;
}

function JobProgress({ id, scope, onDone }: { id: string; scope: string; onDone: (job: BatchJob) => void }) {
  const { t } = useTranslation("studio");
  const job = useBatchJob(scope, id);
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
  const review = !!useMatch("/batches/:batchId/review");
  const { user, permissionsHydrated } = useAuth();
  const { batchId } = useParams();
  const { t } = useTranslation("studio");
  if (!user || !permissionsHydrated) return <p role="status">{t("loading")}</p>;
  if (!batchId || !user.permissions.includes(viewPermission)) return <p role="alert">{t("templates.denied")}</p>;
  const scope = JSON.stringify(["batch", user.tenant, user.id, batchId]);
  return <Workspace key={scope} id={batchId} scope={scope} review={review} canEdit={user.permissions.includes(designPermission)} />;
}

function Workspace({ id, scope, review, canEdit }: { id: string; scope: string; review: boolean; canEdit: boolean }) {
  const { t } = useTranslation("studio");
  const { hash, search } = useLocation();
  const requestedStatus = new URLSearchParams(search).get("status");
  const initialStatus = rowStatuses.find((s) => s === requestedStatus) ?? "ready";
  const client = useQueryClient();
  const batchKey = ["batch", scope];
  const batch = useQuery({ queryKey: batchKey, queryFn: () => readBatch(id), refetchOnWindowFocus: false });
  const detail = batch.data;
  const version = useQuery({ queryKey: ["batch-version", scope, detail?.templateVersionId], enabled: !!detail,
    queryFn: () => readVersion(detail!.templateVersionId) });
  const roster = useQuery({ queryKey: ["batch-roster", scope, detail?.importId, detail?.dataRevision], enabled: !!detail?.importId,
    queryFn: () => readRoster(id, detail!.importId!) });
  const write = useStudioSubmit<BatchCommand>(scope);
  type Patch = Changes & { importId: string; expectedDataRevision: number };
  const correction = useStudioSubmit<Patch>(scope + ".correct");
  const jobSlot = scope + ".job";
  const [localJob, setLocalJob] = useState(() => sessionStorage.getItem(jobSlot));
  const [finished, setFinished] = useState<string[]>([]);
  const [notice, setNotice] = useState("");
  const [conflict, setConflict] = useState(false);
  const [importLocked, setImportLocked] = useState(false);
  const jobs = [...new Set([localJob, ...(detail?.activeJobIds ?? [])])].filter((job): job is string => !!job && !finished.includes(job));
  const busy = write.pending || correction.pending || jobs.length > 0 || batch.isFetching;
  const disabled = !canEdit || busy || conflict;
  const locked = importLocked || ["locked", "issued", "exporting", "completed"].includes(detail?.status.toLowerCase() ?? "");
  const importSlot = scope + ".import." + detail?.importId;
  const revisionSlot = importSlot + "." + detail?.dataRevision;
  const rules = roster.data?.confirmedRules ?? stored<Rules>(revisionSlot + ".rules");
  const suggestion = stored<Suggestion>(revisionSlot + ".suggestion") ?? null;
  const validation = stored<Validation>(scope + ".validation." + detail?.validationId);

  useEffect(() => {
    if (hash && roster.data) document.getElementById(hash.slice(1))?.scrollIntoView();
  }, [hash, roster.data]);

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
      if (request.action === "validations") {
        const { mapping, filters, dateInputFormat } = request.body;
        sessionStorage.setItem(revisionSlot + ".submitted", JSON.stringify({ mapping, filters, dateInputFormat }));
      }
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
    if (job.kind === "preview" && job.result) {
      sessionStorage.setItem(scope + ".preview." + job.result.previewId, JSON.stringify(job.result));
    }
    if (job.kind === "filterSuggestion" && job.result) {
      sessionStorage.setItem(source + ".suggestion", JSON.stringify(job.result));
    }
    if (job.kind === "validate" && job.result) {
      const { validationId, dataRevision } = job.result;
      const confirmed = sessionStorage.getItem(source + ".submitted");
      if (confirmed && source.startsWith(importSlot + ".")) sessionStorage.setItem(importSlot + "." + dataRevision + ".rules", confirmed);
      if (detail?.validationId && detail.validationId !== validationId) sessionStorage.removeItem(scope + ".selection." + detail.validationId);
      sessionStorage.setItem(scope + ".validation." + validationId, JSON.stringify(job.result));
    }
    setFinished((ids) => [...ids, job.jobId]);
    if (sessionStorage.getItem(jobSlot) === job.jobId) { sessionStorage.removeItem(jobSlot); setLocalJob(null); }
    sessionStorage.removeItem(scope + ".source." + job.jobId);
    void batch.refetch();
  }
  async function save(changes: Changes) {
    if (!detail?.importId || !rules || disabled) return;
    const input = { importId: detail.importId, expectedDataRevision: detail.dataRevision, ...changes };
    await correction.submit(input, async (request, key) => {
      let result;
      try { result = await correctRoster(id, request, key); }
      catch (cause) {
        handleConflict(cause);
        throw cause;
      }
      if (detail.validationId) sessionStorage.removeItem(scope + ".selection." + detail.validationId);
      const newSlot = scope + ".import." + result.importId + "." + result.dataRevision;
      sessionStorage.setItem(newSlot + ".rules", JSON.stringify(rules));
      sessionStorage.setItem(newSlot + ".submitted", JSON.stringify(rules));
      client.setQueryData<Batch>(batchKey, (last) => last && { ...last, dataRevision: result.dataRevision, validationId: null, previewId: null });
      setNotice(t("review.stale"));
      await write.submit({ action: "validations", body: { importId: result.importId, expectedDataRevision: result.dataRevision, ...rules } }, async (command, validationKey) => {
        const ref = await startBatchJob(id, command, validationKey);
        sessionStorage.setItem(scope + ".source." + ref.jobId, newSlot);
        rememberJob(ref.jobId);
      });
      await batch.refetch();
    });
  }
  const base = "/batches/" + encodeURIComponent(id);
  const loadErrors = [batch, ...(detail?.importId ? [version, roster] : [])].filter((q) => q.error);
  return <main className="mx-auto w-full max-w-5xl space-y-5">
    <header className="space-y-2"><Link className="text-sm underline" to="/templates">{t("templates.title")}</Link>
      <h1 className="text-2xl font-semibold">{t(review ? "review.title" : "batch.prepare")}</h1>
      {detail && <><h2>{detail.name}</h2><p className="break-all text-sm text-muted-foreground">{t("batch.version", { id: detail.templateVersionId })}</p>
        <nav className="flex flex-wrap gap-4"><Link className="underline" to={base}>{t("issue.detail")}</Link>
          <Link className="underline" aria-current={!review ? "page" : undefined} to={base + "/prepare"}>{t("batch.prepare")}</Link>
          <Link className="underline" aria-current={review ? "page" : undefined} to={base + "/review"}>{t("review.title")}</Link></nav></>}
    </header>
    {loadErrors.map((q, i) => <p key={i} role="alert">{q.error?.message} <Button variant="link" onClick={() => void q.refetch()}>{t("retry")}</Button></p>)}
    {(!detail && !batch.error || detail?.importId && (roster.isPending || version.isPending)) && <p role="status">{t("loading")}</p>}
    {detail && jobs.map((job) => <JobProgress key={job} id={job} scope={scope} onDone={complete} />)}
    {(write.error || correction.error) && <p role="alert">{write.error || correction.error}</p>}
    {conflict && <p role="alert">{t("batch.conflict")} <Button variant="outline" onClick={() => void batch.refetch().then((result) => {
      if (result.isSuccess) { setConflict(false); write.clearError(); correction.clearError(); }
    })}>{t("reload")}</Button></p>}
    {notice && <p role="status">{notice}</p>}
    {detail && !review && <RosterUpload key={detail.dataRevision} batch={detail} scope={scope} disabled={disabled} locked={locked}
      onImport={(fileAssetId) => start({ action: "imports", body: { fileAssetId, expectedDataRevision: detail.dataRevision } })} />}
    {detail?.importId && roster.data && version.data && !review && <RosterRules key={revisionSlot} roster={roster.data} fields={version.data.scene.fields}
      initial={rules} disabled={disabled} suggestion={suggestion}
      onSuggest={(prompt) => void start({ action: "filter-suggestions", body: { importId: detail.importId!, expectedDataRevision: detail.dataRevision, prompt } })}
      onValidate={(confirmed) => void start({ action: "validations", body: { importId: detail.importId!, expectedDataRevision: detail.dataRevision, ...confirmed } })} />}
    {detail?.validationId && !review && <section className="space-y-2">
      {validation && <nav className="flex flex-wrap gap-4">{rowStatuses.map((status) =>
        <Link key={status} className="underline" to={base + "/review?status=" + status}>{t(`row.${status}`)} · {validation.counts[status]}</Link>
      )}</nav>}
      <Button asChild><Link to={base + "/review"}>{t("review.open")}</Link></Button>
    </section>}
    {detail && review && !detail.validationId && <p>{t("review.pending")} <Link className="underline" to={base + "/prepare#mapping"}>{t("rules.mapping")}</Link></p>}
    {detail?.validationId && roster.data && review && <>
      {!rules && <p>{t("review.rulesRequired")} <Link className="underline" to={base + "/prepare#mapping"}>{t("rules.mapping")}</Link></p>}
      <RosterReview key={detail.validationId} scope={scope} batchId={id} roster={roster.data} validationId={detail.validationId}
        previewId={detail.previewId} onPreview={(body) => start({ action: "previews", body })}
        counts={validation?.counts} disabled={disabled} canCorrect={!disabled && !!rules} initialStatus={initialStatus} onCorrect={(changes) => void save(changes)} />
    </>}
  </main>;
}
