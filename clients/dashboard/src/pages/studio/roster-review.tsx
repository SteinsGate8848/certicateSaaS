import { useState } from "react";
import { useQueries, useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";

import { listRows, rowStatuses, type Counts, type Roster, type RowStatus } from "@/api/certificate-batches";

function Pages({ page, total, change }: { page: number; total: number; change: (page: number) => void }) {
  const { t } = useTranslation("studio");
  if (total < 2) return null;
  return <div className="flex items-center gap-2">
    <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => change(page - 1)}>{t("templates.previous")}</Button>
    {t("templates.page", { page, total })}
    <Button size="sm" variant="outline" disabled={page >= total} onClick={() => change(page + 1)}>{t("templates.next")}</Button>
  </div>;
}

export function RosterReview({ batchId, scope, validationId, counts, roster, disabled, initialStatus }: {
  batchId: string; scope: string; validationId: string; counts?: Counts; roster: Roster; disabled: boolean;
  initialStatus: RowStatus;
}) {
  const { t } = useTranslation("studio");
  const [status, setStatus] = useState<RowStatus>(initialStatus);
  const [rowPage, setRowPage] = useState(1);
  const selectKey = scope + ".selection." + validationId;
  type Selection = { all: boolean; ids: string[] };
  const [selection, setSelection] = useState<Selection>(() => JSON.parse(sessionStorage.getItem(selectKey) ?? '{"all":false,"ids":[]}'));
  const totals = useQueries({ queries: rowStatuses.map((s) => ({
    queryKey: ["batch-count", scope, validationId, s], queryFn: () => listRows(batchId, validationId, s, 1, 1), enabled: !counts,
  })) });
  const rows = useQuery({ queryKey: ["batch-rows", scope, validationId, status, rowPage], queryFn: () => listRows(batchId, validationId, status, rowPage) });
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
        </td>{roster.columns.map((c) => <td className="whitespace-pre-wrap p-2" key={c.id}>{row.values[c.id]}</td>)}<td>{row.reasonCodes.join(", ")}</td></tr>)}</tbody></table></div> : <p>{t("review.noRows")}</p>)}
      <Pages page={rowPage} total={rows.data?.totalPages ?? 0} change={setRowPage} />
    </section></div>;
}
