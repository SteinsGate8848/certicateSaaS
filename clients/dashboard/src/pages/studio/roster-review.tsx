import { useState } from "react";
import { Link } from "react-router-dom";
import { useQueries, useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";

import { listIssues, listRows, rowStatuses, type Changes, type Counts, type Issue, type Roster, type RowStatus } from "@/api/certificate-batches";
import { PreviewPanel } from "./roster-preview";
import type { BatchCommand, Selection } from "@/api/certificate-batches";
import { selectStyle } from "./roster-rules";

function Pages({ page, total, change }: { page: number; total: number; change: (page: number) => void }) {
  const { t } = useTranslation("studio");
  if (total < 2) return null;
  return <div className="flex items-center gap-2">
    <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => change(page - 1)}>{t("templates.previous")}</Button>
    {t("templates.page", { page, total })}
    <Button size="sm" variant="outline" disabled={page >= total} onClick={() => change(page + 1)}>{t("templates.next")}</Button>
  </div>;
}

function IssueDetail({ issue, disabled, prepare, onCorrect }: {
  issue: Issue; disabled: boolean; prepare: string; onCorrect: (changes: Changes) => void;
}) {
  const { t } = useTranslation("studio");
  const [value, setValue] = useState(issue.rawValue ?? "");
  const [open, setOpen] = useState(false);
  const canSave = !disabled && !!issue.rowId && !!issue.columnId && value !== (issue.rawValue ?? "");
  const range = issue.sourceLineStart === issue.sourceLineEnd ? issue.sourceLineStart : [issue.sourceLineStart, issue.sourceLineEnd].join("–");
  return <article className="space-y-2 border-t py-3">
    <strong>{issue.message}</strong> <span className="text-xs text-muted-foreground">{issue.code}</span>
    {issue.scope === "cell" ? <>
      <div><Button variant="link" className="h-auto p-0" aria-expanded={open} onClick={() => setOpen(!open)}>
        {t("review.location", { line: range, column: issue.columnLetter, header: issue.columnHeader })}</Button></div>
      {open && <div className="space-y-2 rounded border p-3">
        <p>{t("review.recordField", { n: issue.recordNumber, field: issue.fieldKey })}</p>
        <p className="whitespace-pre-wrap">{t("review.original", { value: issue.rawValue || t("review.blank") })}</p>
        {issue.suggestion && <p>{issue.suggestion}</p>}
        <label className="grid gap-1">{t("review.newValue")}<textarea className="min-h-16 rounded-md border bg-background p-2" value={value} disabled={disabled} onChange={(e) => setValue(e.target.value)} /></label>
        <Button disabled={!canSave} onClick={() => {
          if (issue.rowId && issue.columnId) onCorrect({ changes: [{ rowId: issue.rowId, columnId: issue.columnId, value }], acknowledgedIssueIds: [] });
        }}>{t("review.save")}</Button>
        {issue.severity === "warning" && <Button className="ml-2" variant="outline" disabled={disabled}
          onClick={() => onCorrect({ changes: [], acknowledgedIssueIds: [issue.issueId] })}>{t("review.ack")}</Button>}
      </div>}
    </> : <p>{issue.fieldKey} <Link className="underline" to={prepare + (issue.scope === "file" ? "#upload" : "#mapping")}>{t(issue.scope === "file" ? "csv.choose" : "rules.mapping")}</Link></p>}
  </article>;
}

export function RosterReview({ batchId, scope, validationId, counts, roster, disabled, canCorrect, initialStatus, onCorrect, previewId, onPreview }: {
  previewId: string | null; onPreview: (body: Extract<BatchCommand, { action: "previews" }>["body"]) => Promise<void>;
  batchId: string; scope: string; validationId: string; counts?: Counts; roster: Roster; disabled: boolean; canCorrect: boolean;
  initialStatus: RowStatus; onCorrect: (changes: Changes) => void;
}) {
  const { t } = useTranslation("studio");
  const [severity, setSeverity] = useState<Issue["severity"]>("error");
  const [issuePage, setIssuePage] = useState(1);
  const [status, setStatus] = useState<RowStatus>(initialStatus);
  const [rowPage, setRowPage] = useState(1);
  const selectKey = scope + ".selection." + validationId;
  const [selection, setSelection] = useState<Selection>(() => JSON.parse(sessionStorage.getItem(selectKey) ?? '{"all":false,"ids":[]}'));
  const totals = useQueries({ queries: rowStatuses.map((s) => ({
    queryKey: ["batch-count", scope, validationId, s], queryFn: () => listRows(batchId, validationId, s, 1, 1), enabled: !counts,
  })) });
  const issues = useQuery({ queryKey: ["batch-issues", scope, validationId, severity, issuePage], queryFn: () => listIssues(batchId, validationId, severity, issuePage) });
  const rows = useQuery({ queryKey: ["batch-rows", scope, validationId, status, rowPage], queryFn: () => listRows(batchId, validationId, status, rowPage) });
  const prepare = "/batches/" + encodeURIComponent(batchId) + "/prepare";
  const ready = counts?.ready ?? totals[0].data?.totalCount;
  const selectedCount = selection.all ? Math.max(0, (ready ?? 0) - selection.ids.length) : selection.ids.length;
  function choose(next: Selection) { setSelection(next); sessionStorage.setItem(selectKey, JSON.stringify(next)); }
  const canSelectAll = !disabled && !!ready;
  const canClearSelection = !disabled && selectedCount > 0;
  return <div className="space-y-4">
    <section className="space-y-3 rounded-lg border bg-card p-5"><h2 className="text-lg font-semibold">{t("review.rows")}</h2>
      <div className="flex flex-wrap gap-2">{rowStatuses.map((s, i) =>
        <Button variant={s === status ? "default" : "outline"} aria-pressed={s === status} key={s} onClick={() => { setStatus(s); setRowPage(1); }}>
          {t(`row.${s}`)} · {counts?.[s] ?? totals[i].data?.totalCount ?? "…"}
        </Button>)}</div>
      {totals.some((q) => q.isError) && <Button variant="link" onClick={() => totals.forEach((q) => { if (q.isError) void q.refetch(); })}>{t("retry")}</Button>}
      <div className="flex flex-wrap items-center gap-3"><p>{t("review.selected", { count: selectedCount })}</p>
        <Button size="sm" variant="outline" disabled={!canSelectAll} onClick={() => choose({ all: true, ids: [] })}>{t("review.all")}</Button>
        <Button size="sm" variant="ghost" disabled={!canClearSelection} onClick={() => choose({ all: false, ids: [] })}>{t("review.clear")}</Button></div>
      {rows.isPending && <p role="status">{t("loading")}</p>}
      {rows.error && <p role="alert">{rows.error.message} <Button variant="link" onClick={() => void rows.refetch()}>{t("retry")}</Button></p>}
      {rows.data && (rows.data.items.length ? <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead><tr>
        <th scope="col">{t("review.record")}</th>{roster.columns.map((c) => <th scope="col" className="p-2" key={c.id}>{c.letter} · {c.header}</th>)}<th scope="col">{t("review.reason")}</th></tr></thead>
        <tbody>{rows.data.items.map((row) => <tr className="border-t" key={row.rowId}><td>
          {row.status === "ready" && <input aria-label={t("review.select", { n: row.recordNumber })} type="checkbox" disabled={disabled} checked={selection.all !== selection.ids.includes(row.rowId)}
            onChange={() => choose({ ...selection, ids: selection.ids.includes(row.rowId) ? selection.ids.filter((id) => id !== row.rowId) : [...selection.ids, row.rowId] })} />} {row.recordNumber}
        </td>{roster.columns.map((c) => <td className="whitespace-pre-wrap p-2" key={c.id}>{row.values[c.id]}</td>)}<td>{row.reasonCodes.join(", ")}
          {(row.status === "ready" || row.status === "review") && <Button variant="link" size="sm" disabled={disabled}
            onClick={() => void onPreview({ validationId, strategy: "selected", rowIds: [row.rowId] })}>{t("preview.record", { n: row.recordNumber })}</Button>}
        </td></tr>)}</tbody></table></div> : <p>{t("review.noRows")}</p>)}
      <Pages page={rowPage} total={rows.data?.totalPages ?? 0} change={setRowPage} />
    </section>
    <PreviewPanel key={previewId} batchId={batchId} scope={scope} previewId={previewId} validationId={validationId}
      explicitIds={selection.all ? [] : selection.ids} selectedCount={selectedCount} disabled={disabled} onPreview={onPreview} />
    <section className="space-y-3 rounded-lg border bg-card p-5"><h2 className="text-lg font-semibold">{t("review.issues")}</h2>
      <label>{t("review.severity")} <select className={selectStyle} value={severity} onChange={(e) => { setSeverity(e.target.value as Issue["severity"]); setIssuePage(1); }}>
        <option value="error">{t("review.errors")}</option><option value="warning">{t("review.warnings")}</option></select></label>
      {issues.isPending && <p role="status">{t("loading")}</p>}
      {issues.error && <p role="alert">{issues.error.message} <Button variant="link" onClick={() => void issues.refetch()}>{t("retry")}</Button></p>}
      {issues.data?.items.map((issue) => <IssueDetail key={issue.issueId} issue={issue} disabled={!canCorrect} prepare={prepare} onCorrect={onCorrect} />)}
      {issues.data && !issues.data.items.length && <p>{t("review.noIssues")}</p>}
      <Pages page={issuePage} total={issues.data?.totalPages ?? 0} change={setIssuePage} />
    </section></div>;
}
