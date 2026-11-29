import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ArrowUp, MessageSquare, MousePointer2, Sparkles } from "lucide-react";
import { Button } from "@/components/ui/button";
import { readEditJob, reviseDraft, type Draft, type EditJob, type JobRef, type Proposal, type RevisionRequest } from "@/api/certificate-studio";
import { ApiRequestError } from "@/lib/api-client";

type StoredEdit = { key: string; request: RevisionRequest; job?: JobRef };
type ChatTurn = { key: string; prompt: string; reply: string; targets: string[] };
type Props = {
  scope: string; draftId: string; selected?: string; revision: number; saved: boolean; disabled: boolean;
  flush: () => Promise<Draft>; apply: (proposal: Proposal) => Promise<boolean>;
  reportConflict: (cause: unknown) => void;
  preview: (proposal: Proposal | null) => void; showingCandidate: boolean;
};
export function RevisionPanel({ scope, draftId, selected, revision, saved, disabled, flush, apply, preview, showingCandidate, reportConflict }: Props) {
  const { t } = useTranslation("studio");
  const storageKey = scope + ".ai";
  const [active, setActive] = useState<StoredEdit | null>(() => {
    try { return JSON.parse(sessionStorage.getItem(storageKey) ?? "null") as StoredEdit | null; }
    catch { return null; }
  });
  const [history, setHistory] = useState<ChatTurn[]>(() => {
    try { return JSON.parse(sessionStorage.getItem(storageKey + ".history") ?? "[]") as ChatTurn[]; }
    catch { return []; }
  });
  const [prompt, setPrompt] = useState("");
  const [result, setResult] = useState<EditJob | null>(null);
  const [error, setError] = useState("");
  const [sending, setSending] = useState(false);
  const [pollAttempt, setPollAttempt] = useState(0);
  const submitting = useRef(false);
  const thread = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLTextAreaElement>(null);

  useEffect(() => {
    if (thread.current) thread.current.scrollTop = thread.current.scrollHeight;
  }, [active?.key, result?.status, history.length, error]);

  function archive(edit: StoredEdit, reply: string, previous = history) {
    const turn = { key: edit.key, prompt: edit.request.prompt, targets: edit.request.targetElementIds, reply };
    // Keep only the conversation summary. Candidate scenes belong to their original jobs.
    const turns = [...previous.filter((item) => item.key !== turn.key), turn].slice(-40);
    sessionStorage.setItem(storageKey + ".history", JSON.stringify(turns));
    setHistory(turns);
    return turns;
  }

  function remember(edit: StoredEdit | null) {
    if (edit) sessionStorage.setItem(storageKey, JSON.stringify(edit));
    else sessionStorage.removeItem(storageKey);
    setActive(edit);
  }

  async function submit(rawPrompt: string, targets: string[], retry?: StoredEdit) {
    if (!rawPrompt.trim() || submitting.current || disabled) return;
    submitting.current = true;
    setSending(true);
    setError("");
    preview(null);
    let submitted: StoredEdit | undefined;
    let priorTurns = history;
    try {
      const baseline = await flush();
      // The same intent survives a lost POST response. A changed baseline needs a new intent.
      const edit: StoredEdit = retry && retry.request.baseRevision === baseline.revision ? retry : {
        key: crypto.randomUUID(),
        request: { baseRevision: baseline.revision, mode: "revise", prompt: rawPrompt, targetElementIds: targets, referenceFileIds: [] },
      };
      if (active && active.key !== edit.key) {
        priorTurns = archive(active, lastReply);
      }
      setResult(null);
      submitted = edit;
      remember(edit);
      setPrompt("");
      const job = await reviseDraft(draftId, edit.request, edit.key);
      remember({ ...edit, job });
    } catch (cause) {
      if (cause instanceof ApiRequestError && cause.status === 409 && cause.problem?.currentRevision != null) reportConflict(cause);
      if (submitted && cause instanceof ApiRequestError && cause.status < 500 && cause.status !== 408) {
        archive(submitted, cause.message, priorTurns);
        remember(null);
      }
      setError(cause instanceof Error ? cause.message : t("ai.failed"));
    } finally {
      submitting.current = false;
      setSending(false);
    }
  }

  useEffect(() => {
    if (!active?.job) return;
    const controller = new AbortController();
    let timer: number;
    async function poll(job: JobRef) {
      try {
        const next = await readEditJob(job.jobId, controller.signal);
        if (controller.signal.aborted) return;
        setResult(next);
        if (next.status === "queued" || next.status === "running") {
          timer = window.setTimeout(() => void poll(next), Math.max(1, next.pollAfterMs));
        }
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : t("ai.failed"));
      }
    }
    const job = active.job;
    timer = window.setTimeout(() => void poll(job), job.pollAfterMs);
    return () => { controller.abort(); window.clearTimeout(timer); };
  }, [active, pollAttempt, t]);

  function finish(reply: string) {
    if (active) archive(active, reply);
    remember(null);
    setResult(null);
    setError("");
    preview(null);
  }

  const finished = result?.status === "succeeded" || result?.status === "partiallySucceeded";
  const outcome = finished ? result.result : null;
  const proposal = outcome && outcome.outcome !== "needsClarification" ? outcome : null;
  const stale = proposal && (!saved || revision !== proposal.baseRevision);
  const waiting = !!active?.job && !finished && result?.status !== "failed";
  const lastReply = result?.error?.message ?? (outcome?.outcome === "needsClarification" ? outcome.question
    : proposal ? t("ai.changed", { elements: proposal.changedElementIds.join(", ") }) : error || t("ai.dismissed"));
  const nextPrompt = prompt.trim() ? prompt : (proposal ? active?.request.prompt : "") ?? "";
  const canSubmit = !!nextPrompt.trim() && !sending && !disabled && !waiting;
  const interrupted = active && !active.job && !sending;
  function send() {
    if (!canSubmit) return;
    void submit(nextPrompt, selected ? [selected] : [],
      active && !active.job && active.request.prompt === nextPrompt && active.request.targetElementIds.join() === (selected ?? "") ? active : undefined);
  }

  function userMessage(message: string, targets: string[]) {
    return <div className="studio-user-message">
      {targets.length > 0 && <span className="mb-1 block text-xs text-muted-foreground">{t("ai.target", { target: targets.join(", ") })}</span>}
      {message}
    </div>;
  }
  return <section className="studio-chat" aria-label={t("ai.heading")}>
    <h2 className="flex items-center gap-2 border-b px-4 py-3 text-sm font-semibold"><MessageSquare className="size-4" aria-hidden />{t("ai.chat")}</h2>
    <div ref={thread} role="log" aria-label={t("ai.chat")} className="studio-thread space-y-3 text-sm">
      {!active && !history.length && !error && <div className="space-y-3">
        <p className="flex items-start gap-2 text-muted-foreground"><Sparkles className="mt-0.5 size-4 shrink-0 text-primary" aria-hidden />{t("ai.start")}</p>
        <Button size="sm" variant="outline" className="h-auto whitespace-normal text-left" onClick={() => {
          setPrompt(t("ai.placeholder")); input.current?.focus();
        }}>{t("ai.placeholder")}</Button>
      </div>}
      {history.map((turn) => <div key={turn.key} className="space-y-2">
        {userMessage(turn.prompt, turn.targets)}
        <p className="text-muted-foreground" role={turn === history.at(-1) && turn.reply === error ? "alert" : undefined}>{turn.reply}</p>
      </div>)}
      {active && userMessage(active.request.prompt, active.request.targetElementIds)}
      {sending && <p role="status">{t("ai.sending")}</p>}
      {interrupted && <Button size="sm" variant="outline" disabled={disabled}
        onClick={() => void submit(active.request.prompt, active.request.targetElementIds, active)}>{t("ai.retry")}</Button>}
    {active?.job && <p className="break-all text-xs text-muted-foreground" role="status">
      {t("ai.job", { id: active.job.jobId, status: result?.status ?? active.job.status })}
      {waiting && result?.progress && <span> · {t("ai.progress", result.progress)}</span>}
    </p>}
    {error && (active || history.at(-1)?.reply !== error) && <div role="alert" className="text-sm">{error}
      {active?.job && <Button size="sm" variant="link" onClick={() => { setError(""); setPollAttempt((n) => n + 1); }}>{t("retry")}</Button>}
    </div>}
    {result?.error && <p role="alert">{result.error.message}</p>}
    {outcome?.outcome === "needsClarification" && <div className="space-y-2">
      <p>{outcome.question}</p>
      {outcome.elementIds.map((id) => <Button key={id} size="sm" variant="outline" disabled={sending || disabled}
        onClick={() => void submit(active!.request.prompt, [id])}>{id}</Button>)}
    </div>}
    {proposal && <div className="space-y-2 text-sm">
      <p>{t("ai.changed", { elements: proposal.changedElementIds.join(", ") })}</p>
      {stale && <p role="status">{t("ai.stale")}</p>}
      <div className="flex flex-wrap gap-2">
        <Button size="sm" variant="outline" aria-pressed={showingCandidate}
          onClick={() => preview(showingCandidate ? null : proposal)}>{t(showingCandidate ? "ai.original" : "ai.preview")}</Button>
        <Button size="sm" disabled={!!stale || disabled} onClick={async () => {
          if (await apply(proposal)) finish(t("ai.applied", { elements: proposal.changedElementIds.join(", ") }));
          else preview(null);
        }}>{t("ai.apply")}</Button>
      </div>
    </div>}
    {active && !sending && <Button variant="ghost" size="sm" disabled={disabled}
      onClick={() => finish(t("ai.dismissed"))}>{t("ai.discard")}</Button>}
    </div>
    <form className="m-3 mt-0 rounded-xl border bg-background p-2.5 focus-within:border-primary" onSubmit={(event) => { event.preventDefault(); send(); }}>
      <label className="sr-only" htmlFor="revision-prompt">{t("ai.heading")}</label>
      <textarea id="revision-prompt" ref={input} rows={2} className="block w-full resize-none bg-transparent p-1 text-sm focus:outline-none"
        placeholder={t("ai.compose")} value={prompt} onChange={(event) => setPrompt(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) { event.preventDefault(); send(); }
        }} />
      <div className="flex items-center justify-between gap-1">
        <span className="flex min-w-0 items-center gap-1 text-xs text-muted-foreground"><MousePointer2 className="size-3 shrink-0" aria-hidden />
          <span className="truncate">{selected ?? t("ai.wholeDraft")}</span></span>
        <Button size="sm" type="submit" disabled={!canSubmit}><ArrowUp aria-hidden />
          {t(!prompt.trim() && proposal ? "ai.regenerate" : "ai.request")}</Button>
      </div>
    </form>
  </section>;
}
