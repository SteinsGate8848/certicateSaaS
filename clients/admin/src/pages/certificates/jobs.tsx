import { useQuery } from "@tanstack/react-query";
import { useForm, useWatch } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Link, useSearchParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { FileBadge2 } from "lucide-react";
import { findCertificateJobs, type JobLookup, type OperationsJob } from "@/api/certificate-jobs";
import { useAuth } from "@/auth/use-auth";
import { EntityPageHeader } from "@/components/list";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { ApiRequestError, describeError } from "@/lib/api-client";

const searchSchema = z.object({ field: z.enum(["jobId", "orderId"]), id: z.string().trim().regex(/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i) });
const fieldStyle = "grid gap-1.5 text-sm font-medium";

function Result({ job, showOrderLink }: { job: OperationsJob; showOrderLink: boolean }) {
  const { t, i18n } = useTranslation("certificateJobs");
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
  const jobs = useQuery({
    queryKey: ["certificate-ops", scope, lookup],
    enabled: !!id,
    queryFn: ({ signal }) => findCertificateJobs(lookup, signal),
    refetchOnWindowFocus: true,
    refetchInterval(query) {
      if (query.state.error) return false;
      const items = query.state.data?.items;
      const active = items?.some((job) => job.status === "queued" || job.status === "running");
      return active ? 2500 : false;
    },
  });
  const denied = jobs.error instanceof ApiRequestError && [401, 403].includes(jobs.error.status);
  const rows = denied ? undefined : jobs.data?.items;
  function search(next: JobLookup) {
    if (next.field === field && next.id === id) void jobs.refetch();
    else setParams({ [next.field]: next.id });
  }
  return (
    <div className="mx-auto max-w-5xl space-y-5">
      <EntityPageHeader icon={FileBadge2} title={t("title")} description={t("description")} />
      <JobSearch key={key} current={lookup} onSearch={search} />
      {id && (
        <section className="space-y-3">
          <Button variant="outline" size="sm" disabled={jobs.isFetching} onClick={() => void jobs.refetch()}>{t("refresh")}</Button>
          {jobs.isPending && <p role="status">{t("loading")}</p>}
          {jobs.error && <p role="alert" className="text-destructive">{describeError(jobs.error)}</p>}
          {rows?.length === 0 && <p role="status">{t("empty")}</p>}
          {rows?.map((job) => <Result key={JSON.stringify([key, job.jobId])} job={job} showOrderLink={field === "jobId"} />)}
        </section>
      )}
    </div>
  );
}
