import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { useTranslation } from "react-i18next";
import type { Batch } from "@/api/certificate-studio";
import { createOrder, requestQuote, type Order, type Quote, type Selection } from "@/api/certificate-batches";
import { env } from "@/env";
import { ApiRequestError } from "@/lib/api-client";
import { Button } from "@/components/ui/button";
import { quoteSelection } from "./use-batch-job";
import { useStudioSubmit } from "./use-studio-submit";

function money(amount: number, currency: string, locale: string) {
  const format = new Intl.NumberFormat(locale, { style: "currency", currency });
  const digits = format.resolvedOptions().maximumFractionDigits ?? 2;
  return format.format(amount / 10 ** digits);
}
function checkout(raw: string | null) {
  if (!raw) return null;
  const url = URL.parse(raw, window.location.origin);
  if (!url) return null;
  const api = new URL(env.apiBase || window.location.origin, window.location.origin);
  const localSandbox = url.protocol === "http:" && ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname)
    && ["localhost", "127.0.0.1", "[::1]"].includes(api.hostname);
  return url.protocol === "https:" || url.origin === window.location.origin || localSandbox ? url.href : null;
}

export function BatchQuote({ batch, scope, canEdit, onOrder, refresh }: {
  batch: Batch; scope: string; canEdit: boolean; onOrder: (id: string) => void; refresh: () => void;
}) {
  const { t, i18n } = useTranslation("studio");
  const previous: Selection = JSON.parse(sessionStorage.getItem(scope + ".selection." + batch.validationId) ?? '{"all":false,"ids":[]}');
  const rangeSlot = JSON.stringify([scope, "quote-range", batch.validationId, batch.previewId, previous]);
  const [allReady, setAllReady] = useState(() => {
    const saved = sessionStorage.getItem(rangeSlot);
    return saved === null ? previous.all && previous.ids.length === 0 : saved === "allReady";
  });
  function changeRange(all: boolean) {
    sessionStorage.setItem(rangeSlot, all ? "allReady" : "roster");
    setAllReady(all);
  }
  const selection: Selection = allReady ? { all: true, ids: [] } : previous;
  const slot = JSON.stringify([scope, "quote", batch.validationId, batch.previewId, selection]);
  const [receipt, setReceipt] = useState<{ slot: string; value: Quote } | null>(() => {
    const saved = sessionStorage.getItem(slot);
    return saved ? { slot, value: JSON.parse(saved) } : null;
  });
  const quote = receipt?.slot === slot ? receipt.value : null;
  const [now, setNow] = useState(Date.now);
  const [expiredId, setExpiredId] = useState("");
  const [quoteError, setQuoteError] = useState("");
  const quoteWrite = useStudioSubmit<{ validationId: string; previewId: string; selection: Selection }>(scope + ".quote");
  const orderWrite = useStudioSubmit<{ quoteId: string }>(scope + ".order");
  useEffect(() => {
    if (!quote) return;
    const timer = window.setTimeout(() => setNow(Date.now()), Math.max(0, Date.parse(quote.expiresAt) - Date.now()) + 15);
    return () => window.clearTimeout(timer);
  }, [quote]);
  const expired = !!quote && (expiredId === quote.quoteId || Date.parse(quote.expiresAt) <= now);
  const busy = quoteWrite.pending || orderWrite.pending;
  const hasSelection = selection.all || selection.ids.length > 0;
  const canQuote = canEdit && !!batch.validationId && !!batch.previewId && hasSelection && !busy;
  const canOrder = canEdit && !!quote && !expired && !busy;
  function handleFailure(cause: unknown) {
    if (cause instanceof ApiRequestError && (cause.status === 409 || cause.status === 410)) {
      const other = cause.problem?.existingOrderId ?? cause.problem?.orderId;
      if (typeof other === "string") onOrder(other);
      if (quote) { setExpiredId(quote.quoteId); sessionStorage.removeItem(slot); }
      setQuoteError(cause.problem?.detail ?? cause.message);
      refresh();
    }
    throw cause;
  }
  function price() {
    if (!canQuote || !batch.validationId || !batch.previewId) return;
    setQuoteError("");
    orderWrite.clearError();
    void quoteWrite.submit({ validationId: batch.validationId, previewId: batch.previewId, selection }, async (input, key) => {
      try {
        const selected = await quoteSelection(batch.batchId, input.validationId, input.selection);
        const result = await requestQuote(batch.batchId, { validationId: input.validationId, previewId: input.previewId, selection: selected }, key);
        sessionStorage.setItem(slot, JSON.stringify(result)); setNow(Date.now()); setReceipt({ slot, value: result });
      } catch (cause) { handleFailure(cause); }
    });
  }
  function place() {
    if (!canOrder || !quote) return;
    void orderWrite.submit({ quoteId: quote.quoteId }, async (input, key) => {
      try {
        const order = await createOrder(batch.batchId, input.quoteId, key);
        sessionStorage.removeItem(slot);
        setReceipt(null);
        onOrder(order.orderId);
        const url = checkout(order.checkoutUrl);
        if (order.status === "awaitingPayment" && url) window.location.assign(url);
      } catch (cause) { handleFailure(cause); }
    });
  }
  const rosterLabel = previous.all ? t("quote.rosterExcept", { count: previous.ids.length }) : t("quote.roster", { count: previous.ids.length });
  return <section className="space-y-3 rounded-lg border bg-card p-5"><h2 className="text-lg font-semibold">{t("quote.title")}</h2>
    {(!batch.validationId || !batch.previewId) && <p>{t("quote.needPreview")} <Link className="underline" to={"/batches/" + batch.batchId + "/review"}>{t("review.title")}</Link></p>}
    <fieldset disabled={busy || !canEdit} className="flex flex-wrap gap-4"><legend className="sr-only">{t("quote.scope")}</legend>
      <label><input type="radio" name="range" checked={allReady} onChange={() => changeRange(true)} /> {t("quote.all")}</label>
      <label><input type="radio" name="range" checked={!allReady} onChange={() => changeRange(false)} /> {rosterLabel}</label></fieldset>
    <Button variant="outline" disabled={!canQuote} onClick={price}>{t("quote.get")}</Button>
    {quote && <div className="space-y-2 border-t pt-3">
      <p>{t("quote.counts", { selected: quote.selectedCount, billable: quote.billableCount })}</p>
      <p>{t("quote.unit", { amount: money(quote.unitAmountMinor, quote.currency, i18n.language) })}</p>
      <p className="text-xl font-semibold">{t("quote.total", { amount: money(quote.totalAmountMinor, quote.currency, i18n.language), currency: quote.currency })}</p>
      <p>{t("quote.expires", { time: new Date(quote.expiresAt).toLocaleString() })}</p>
      {expired && <p role="alert">{t("quote.expired")}</p>}
      <Button disabled={!canOrder} onClick={place}>{t(quote.totalAmountMinor === 0 ? "quote.free" : "quote.pay")}</Button>
    </div>}
    {(quoteError || quoteWrite.error || orderWrite.error) && <p role="alert">{quoteError || quoteWrite.error || orderWrite.error}</p>}
  </section>;
}

export function OrderSummary({ order, canEdit, refresh }: { order: Order; canEdit: boolean; refresh: () => void }) {
  const { t, i18n } = useTranslation("studio");
  const url = checkout(order.checkoutUrl);
  const waiting = order.status === "awaitingPayment";
  const showCheckout = canEdit && waiting && !!url;
  return <section className="space-y-2 rounded-lg border bg-card p-5"><h2 className="text-lg font-semibold">{t("order.title")}</h2>
    <p className="break-all">{order.orderId} · {order.status}</p>
    <p>{t("order.quoted", { amount: money(order.quotedAmountMinor, order.currency, i18n.language), currency: order.currency })}</p>
    {order.settledAmountMinor != null && <p>{t("order.settled", { amount: money(order.settledAmountMinor, order.currency, i18n.language) })}</p>}
    {order.adjustmentAmountMinor != null && <p>{t("order.adjustment", { amount: money(order.adjustmentAmountMinor, order.currency, i18n.language), status: order.adjustmentStatus ?? "—" })}</p>}
    {waiting && <p role="status">{t("order.waiting")}</p>}
    {order.status === "refundPending" && <p role="status">{t("order.refunding")}</p>}
    {showCheckout && <Button asChild><a href={url!}>{t("order.resume")}</a></Button>}
    <Button variant="link" onClick={refresh}>{t("order.refresh")}</Button>
  </section>;
}
