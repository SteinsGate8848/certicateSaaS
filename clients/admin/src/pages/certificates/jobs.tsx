import { useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useForm, useWatch } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Link, useSearchParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { FileBadge2 } from "lucide-react";
import { findCertificateJobs, retryCertificateJob, type JobLookup, type OperationsJob, type RetryRequest } from "@/api/certificate-jobs";
import { useAuth } from "@/auth/use-auth";
import { EntityPageHeader } from "@/components/list";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { ApiRequestError, describeError } from "@/lib/api-client";
import { CertificateOperationsPermissions } from "@/lib/permissions";

const searchSchema = z.object({ field: z.enum(["jobId", "orderId"]), id: z.string().trim().regex(/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i) });
const reasonSchema = z.object({ reason: z.string().trim().min(1).max(500) });
const fieldStyle = "grid gap-1.5 text-sm font-medium";

function RetryForm({ jobId, tenantId, scope, onAccepted, refresh }: {
  jobId: string;
  tenantId: string;
  scope: string;
  onAccepted: (jobId: string, pollAfterMs: number) => void;
  refresh: () => void;
}) {
  const { t } = useTranslation("certificateJobs");
  const slot = JSON.stringify(["ops-retry", scope, tenantId, jobId]);
  const [pendingIntent, setIntent] = useState<RetryRequest | null>(() => {
    const saved = sessionStorage.getItem(slot);
    return saved ? JSON.parse(saved) : null;
  });
  const form = useForm<{ reason: string }>({
    resolver: zodResolver(reasonSchema), defaultValues: { reason: pendingIntent?.reason ?? "" },
  });
  const reserved = useRef(false);
  const mutation = useMutation({ mutationFn: retryCertificateJob, retry: false });
  const reason = useWatch({ control: form.control, name: "reason" });
  const canSubmit = !!reason.trim() && !mutation.isPending;

  function submit({ reason }: { reason: string }) {
    if (reserved.current) return;
    reserved.current = true;
    // Keep one exact request across a lost response or a refresh of this tab.
    const input = pendingIntent ?? { jobId, reason, key: crypto.randomUUID() };
    sessionStorage.setItem(slot, JSON.stringify(input));
    setIntent(input);
    mutation.mutate(input, {
      onSuccess(receipt) {
        sessionStorage.removeItem(slot);
        onAccepted(receipt.jobId, receipt.pollAfterMs);
      },
      onError(error) {
        if (error instanceof ApiRequestError && [400, 403, 404, 422].includes(error.status)) {
          sessionStorage.removeItem(slot);
          setIntent(null);
        }
        refresh();
      },
      onSettled() { reserved.current = false; },
    });
  }

  return (
    <form className="mt-4 grid gap-3 border-t pt-4 sm:grid-cols-[1fr_auto] sm:items-end" onSubmit={(event) => void form.handleSubmit(submit)(event)}>
      <label className={fieldStyle}>
        {t("reason")}
        <Input {...form.register("reason")} required maxLength={500} readOnly={!!pendingIntent} />
      </label>
      <Button type="submit" disabled={!canSubmit}>{t(mutation.isPending ? "sending" : "retry")}</Button>
      {mutation.error && <p className="text-sm text-destructive sm:col-span-2" role="alert">{describeError(mutation.error)}</p>}
    </form>
  );
}

function Result({ job, canRetry, showOrderLink, scope, onAccepted, refresh }: {
  job: OperationsJob;
  canRetry: boolean;
  showOrderLink: boolean;
  scope: string;
  onAccepted: (id: string, interval: number) => void;
  refresh: () => void;
}) {
  const { t, i18n } = useTranslation("certificateJobs");
  const retryJobId = canRetry && job.retryable === true ? job.jobId : null;
  const fields = ["kind", "tenantId", "status", "succeeded", "failed", "orderStatus", "errorCode"] as const;
  const amounts = ["quotedAmountMinor", "settledAmountMinor", "adjustmentAmountMinor"] as const;
  const currency = job.currency ? new Intl.NumberFormat(i18n.language, { style: "currency", currency: job.currency, currencyDisplay: "code" }) : null;
  return (
    <article className="min-w-0 rounded-lg border bg-card p-4">
      <h2 className="text-sm font-semibold">{t(job.jobId ? "jobId" : "orderId")} <span className="break-all font-mono">{job.jobId ?? job.orderId}</span></h2>
      <dl className="mt-4 grid grid-cols-2 gap-4 sm:grid-cols-3">
        {job.jobId && job.orderId && <div className="col-span-2 sm:col-span-1"><dt className="text-xs text-muted-foreground">{t("orderId")}</dt><dd className="break-all font-mono text-sm">{job.orderId}</dd></div>}
        {fields.filter((field) => job[field] != null).map((field) => (
          <div key={field}>
            <dt className="text-xs text-muted-foreground">{t(field)}</dt>
            <dd className="break-words text-sm">{(field === "status" || field === "orderStatus") && job[field]
              ? t(`state.${job[field]}`, { defaultValue: job[field] }) : job[field]}</dd>
          </div>
        ))}
        {currency && amounts.map((field) => job[field] != null && (
          <div key={field}><dt className="text-xs text-muted-foreground">{t(field)}</dt>
            <dd className="text-sm">{currency.format(job[field] / 10 ** (currency.resolvedOptions().maximumFractionDigits ?? 2))}</dd></div>
        ))}
      </dl>
      {showOrderLink && job.orderId && <Link className="mt-3 inline-block text-sm underline" to={{ search: new URLSearchParams({ orderId: job.orderId }).toString() }}>{t("allForOrder")}</Link>}
      {retryJobId && <RetryForm jobId={retryJobId} tenantId={job.tenantId} scope={scope} onAccepted={onAccepted} refresh={refresh} />}
    </article>
  );
}

function JobSearch({ current, onSearch }: { current: JobLookup; onSearch: (lookup: JobLookup) => void }) {
  const { t } = useTranslation("certificateJobs");
  const form = useForm<JobLookup>({ resolver: zodResolver(searchSchema), defaultValues: current });
  const [field, id] = useWatch({ control: form.control, name: ["field", "id"] });
  const hasId = !!id.trim();
  return (
    <form className="grid items-end gap-3 rounded-lg border bg-card p-4 sm:grid-cols-[auto_1fr_auto]" onSubmit={form.handleSubmit(onSearch)}>
      <label className={fieldStyle}>{t("by")}
        <select className="h-9 rounded-md border bg-background px-3" {...form.register("field")}>
          <option value="jobId">{t("jobId")}</option>
          <option value="orderId">{t("orderId")}</option>
        </select>
      </label>
      <label className={fieldStyle}>{t(field)}
        <Input required autoComplete="off" spellCheck={false} {...form.register("id")} />
      </label>
      <Button type="submit" disabled={!hasId}>{t("search")}</Button>
      {form.formState.errors.id && <p role="alert" className="text-sm text-destructive">{t("invalidId")}</p>}
    </form>
  );
}

export function CertificateJobsPage() {
  const { t } = useTranslation("certificateJobs");
  const { user } = useAuth();
  const [params, setParams] = useSearchParams();
  const field = params.has("orderId") ? "orderId" : "jobId";
  const id = params.get(field)?.trim() ?? "";
  const lookup = { field, id } satisfies JobLookup;
  const scope = JSON.stringify([user?.tenant, user?.id]);
  const key = JSON.stringify([scope, field, id]);
  const client = useQueryClient();
  const [receipt, setReceipt] = useState<{ scope: string; id: string; interval: number } | null>(null);
  const tracking = receipt?.scope === scope && receipt.id === id && field === "jobId";
  const interval = tracking ? receipt.interval : 2500;

  const jobs = useQuery({
    queryKey: ["certificate-ops", scope, lookup],
    enabled: !!id,
    queryFn: ({ signal }) => findCertificateJobs(lookup, signal),
    refetchOnWindowFocus: true,
    refetchInterval(query) {
      if (query.state.error) return false;
      const items = query.state.data?.items;
      const active = items?.some((job) => job.status === "queued" || job.status === "running");
      return active || (tracking && !items?.length) ? interval : false;
    },
  });
  const denied = jobs.error instanceof ApiRequestError && [401, 403].includes(jobs.error.status);
  const rows = denied ? undefined : jobs.data?.items;
  const canRetry = user?.permissions.includes(CertificateOperationsPermissions.Retry) === true;
  function search(next: JobLookup) {
    if (next.field === field && next.id === id) void jobs.refetch();
    else setParams({ [next.field]: next.id });
  }
  function accepted(jobId: string, pollAfterMs: number) {
    setReceipt({ scope, id: jobId, interval: Math.max(500, pollAfterMs || 2500) });
    void client.invalidateQueries({ queryKey: ["certificate-ops", scope] });
    search({ field: "jobId", id: jobId });
  }

  return (
    <div className="mx-auto max-w-5xl space-y-5">
      <EntityPageHeader icon={FileBadge2} title={t("title")} description={t("description")} />
      <JobSearch key={key} current={lookup} onSearch={search} />
      {id && (
        <section className="space-y-3">
          <Button variant="outline" size="sm" disabled={jobs.isFetching} onClick={() => void jobs.refetch()}>{t("refresh")}</Button>
          {tracking && <p role="status">{t("updated", { id })}</p>}
          {jobs.isPending && <p role="status">{t("loading")}</p>}
          {jobs.error && <p role="alert" className="text-destructive">{describeError(jobs.error)}</p>}
          {rows?.length === 0 && <p role="status">{t(tracking ? "waiting" : "empty")}</p>}
          {rows?.map((job) => <Result key={JSON.stringify([key, job.jobId])} job={job} canRetry={canRetry && !jobs.error} showOrderLink={field === "jobId"}
            scope={scope} onAccepted={accepted} refresh={() => void jobs.refetch()} />)}
        </section>
      )}
    </div>
  );
}
