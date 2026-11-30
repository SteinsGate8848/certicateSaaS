import { useEffect, useState } from "react";
import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams, useSearchParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { listBatches, readOrder, type Order } from "@/api/certificate-batches";
import { designPermission, readBatch, viewPermission } from "@/api/certificate-studio";
import { useAuth } from "@/auth/use-auth";
import { Button } from "@/components/ui/button";
import { BatchQuote, OrderSummary } from "./batch-order";
import { BatchExports } from "./batch-exports";

export function BatchRecordsPage() {
  const { user, permissionsHydrated } = useAuth();
  const { batchId } = useParams();
  const { t } = useTranslation("studio");
  if (!permissionsHydrated || !user) return <p role="status">{t("loading")}</p>;
  if (!user.permissions.includes(viewPermission)) return <p role="alert">{t("templates.denied")}</p>;
  const scope = JSON.stringify(["batch", user.tenant, user.id, batchId]);
  if (batchId) return <Detail key={scope} id={batchId} scope={scope} canEdit={user.permissions.includes(designPermission)} />;
  return <Records key={scope} scope={scope} />;
}

function Records({ scope }: { scope: string }) {
  const { t } = useTranslation("studio");
  const [page, setPage] = useState(1);
  const batches = useQuery({ queryKey: ["batch-list", scope, page], queryFn: () => listBatches(page), placeholderData: keepPreviousData });
  const canGoBack = page > 1 && !batches.isFetching;
  const canGoNext = page < (batches.data?.totalPages ?? 0) && !batches.isFetching;
  return <main className="mx-auto max-w-5xl space-y-5"><h1 className="text-2xl font-semibold">{t("issue.records")}</h1>
    {batches.isPending && <p role="status">{t("loading")}</p>}
    {batches.error && <p role="alert">{batches.error.message} <Button onClick={() => void batches.refetch()}>{t("retry")}</Button></p>}
    {batches.data && !batches.data.items.length && <p>{t("issue.empty")} <Link className="underline" to="/templates">{t("templates.title")}</Link></p>}
    {!!batches.data?.items.length && <ul className="divide-y rounded-lg border bg-card">
      {batches.data.items.map((batch) => <li className="flex flex-wrap items-center justify-between gap-2 p-4" key={batch.batchId}>
        <Link className="font-semibold underline" to={"/batches/" + encodeURIComponent(batch.batchId)}>{batch.name}</Link>
        <span>{batch.status}</span>{batch.createdAt && <time dateTime={batch.createdAt}>{new Date(batch.createdAt).toLocaleString()}</time>}
      </li>)}</ul>}
    {(batches.data?.totalPages ?? 0) > 1 && <div className="flex items-center gap-2">
      <Button variant="outline" disabled={!canGoBack} onClick={() => setPage(page - 1)}>{t("templates.previous")}</Button>
      {t("templates.page", { page: batches.data?.pageNumber, total: batches.data?.totalPages })}
      <Button variant="outline" disabled={!canGoNext} onClick={() => setPage(page + 1)}>{t("templates.next")}</Button></div>}
  </main>;
}

function Detail({ id, scope, canEdit }: { id: string; scope: string; canEdit: boolean }) {
  const { t } = useTranslation("studio");
  const [params, setParams] = useSearchParams();
  const placingNew = params.get("quote") === "1";
  const client = useQueryClient();
  const batch = useQuery({ queryKey: ["batch", scope], queryFn: () => readBatch(id), staleTime: 0, refetchOnWindowFocus: "always",
    refetchInterval: (q) => {
      if (q.state.data?.activeJobIds.length) return 4000;
      const id = params.get("orderId") || q.state.data?.orderId;
      const status = client.getQueryData<Order>(["certificate-order", scope, id])?.status;
      return status === "authorized" || status === "awaitingPayment" ? 4000 : false;
    } });
  const current = batch.data;
  const orderId = params.get("orderId") || current?.orderId || current?.latestExportOrderId || null;
  const order = useQuery({
    queryKey: ["certificate-order", scope, orderId], queryFn: () => readOrder(id, orderId!), enabled: !!current && !!orderId,
    staleTime: 0, refetchOnWindowFocus: "always",
    refetchInterval: (q) => q.state.data && !["settled", "cancelled", "expired", "refunded"].includes(q.state.data.status) ? 2500 : false,
  });
  const orderStatus = order.data?.status;
  useEffect(() => {
    // Authorization may start a job while checkout is still open. B2 owns its recoverable ID.
    if (orderStatus) void client.invalidateQueries({ queryKey: ["batch", scope] });
  }, [client, scope, orderId, orderStatus]);
  function openOrder(orderId: string) { setParams({ orderId }, { replace: true }); void batch.refetch(); }
  const base = "/batches/" + encodeURIComponent(id);
  const closed = !!order.data && ["settled", "cancelled", "expired", "refunded", "refundPending"].includes(order.data.status);
  const canRequote = canEdit && closed && !placingNew;
  return <main className="mx-auto max-w-5xl space-y-5">
    <Link className="text-sm underline" to="/batches">{t("issue.records")}</Link>
    <header><h1 className="text-2xl font-semibold">{current?.name ?? t("issue.detail")}</h1></header>
    {batch.isPending && <p role="status">{t("loading")}</p>}
    {batch.error && <p role="alert">{batch.error.message} <Button onClick={() => void batch.refetch()}>{t("retry")}</Button></p>}
    {current && <><nav className="flex flex-wrap gap-4">
      <Link className="underline" to={base + "/prepare"}>{t("batch.prepare")}</Link>
      <Link className="underline" to={base + "/review"}>{t("review.title")}</Link>
      {current.validationId && <Link className="underline" to={base + "/review?status=excluded"}>{t("issue.excluded")}</Link>}
      {current.latestExportOrderId && current.latestExportOrderId !== orderId && <button className="underline" onClick={() => openOrder(current.latestExportOrderId!)}>{t("issue.previous")}</button>}
      {current.orderId && current.orderId !== orderId && <button className="underline" onClick={() => openOrder(current.orderId!)}>{t("issue.current")}</button>}
    </nav>
    {canRequote && <Button variant="outline" onClick={() => setParams({ quote: "1" })}>{t("quote.new")}</Button>}
    {(!orderId || placingNew) && <BatchQuote key={[current.validationId, current.previewId, placingNew].join("/")} batch={current} scope={scope} canEdit={canEdit}
      onOrder={openOrder} refresh={() => void batch.refetch()} />}
    {orderId && order.isPending && <p role="status">{t("loading")}</p>}
    {order.error && <p role="alert">{order.error.message} <Button variant="link" onClick={() => void order.refetch()}>{t("retry")}</Button></p>}
    {order.data && <><OrderSummary order={order.data} canEdit={canEdit} refresh={() => void order.refetch()} />
      <BatchExports key={order.data.orderId} batch={current} scope={scope} order={order.data} canEdit={canEdit}
        refresh={() => { void order.refetch(); void batch.refetch(); }} /></>}
    </>}
  </main>;
}
