import { useEffect, useRef, useState } from "react";
import { replaceEqualDeep } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ArrowUp, MessageSquare, MousePointer2, Sparkles } from "lucide-react";
import { Button } from "@/components/ui/button";
import { readEditJob, reviseDraft, type Draft, type EditJob, type JobRef, type Proposal, type RevisionRequest, type Scene } from "@/api/certificate-studio";
import { paperPresets } from "./sample";
import { AssetUpload } from "./asset-upload";
import { ApiRequestError } from "@/lib/api-client";

type StoredEdit = { key: string; request: RevisionRequest; backgroundOnly?: boolean; job?: JobRef };
type ReferenceImage = { id: string; name: string; selected: boolean };
type ChatTurn = { key: string; prompt: string; reply: string; targets: string[] };
type Props = {
  scope: string; draftId: string; selected?: string; revision: number; saved: boolean; disabled: boolean;
  currentScene: Scene;
  prepareBackground: () => Promise<Draft>;
  onPaperChange: (id: string) => void;
  flush: () => Promise<Draft>; apply: (proposal: Proposal) => Promise<boolean>;
  reportConflict: (cause: unknown) => void;
  preview: (proposal: Proposal | null) => void; showingCandidate: boolean;
};
function preservedLayout(scene: Scene) {
  const layers = scene.elements.filter((element) => element.kind !== "image" || element.role !== "background");
  return [scene.page.widthMm, scene.page.heightMm, scene.fields, layers];
}
export function RevisionPanel({ scope, draftId, selected, revision, saved, disabled, currentScene, prepareBackground, onPaperChange, flush, apply, preview, showingCandidate, reportConflict }: Props) {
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
  const [mode, setMode] = useState<RevisionRequest["mode"]>(() => active?.request.mode ?? "revise");
  const [references, setReferences] = useState<ReferenceImage[]>(() => {
    try { return JSON.parse(sessionStorage.getItem(storageKey + ".references") ?? "[]") as ReferenceImage[]; }
    catch { return []; }
  });
  useEffect(() => {
    sessionStorage.setItem(storageKey + ".references", JSON.stringify(references));
  }, [references, storageKey]);
  const [uploading, setUploading] = useState(false);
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

  type EditInput = Omit<RevisionRequest, "baseRevision">;
  async function submit(input: EditInput, retry?: StoredEdit, backgroundOnly = false, layout?: Proposal) {
    if (!input.prompt.trim() || submitting.current || disabled || uploading) return;
    submitting.current = true;
    setSending(true);
    setError("");
    preview(null);
    let submitted: StoredEdit | undefined;
    let priorTurns = history;
    try {
      // A background retry must run against the layout the designer chose to keep.
      if (layout && !await apply(layout)) return;
      const baseline = backgroundOnly ? await prepareBackground() : await flush();
      // The same intent survives a lost POST response. A changed baseline needs a new intent.
      const edit: StoredEdit = retry && retry.request.baseRevision === baseline.revision ? retry : {
        key: crypto.randomUUID(),
        request: { ...input, baseRevision: baseline.revision, ...(backgroundOnly && { backgroundOnly: true }) }, backgroundOnly,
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
  const savedBackground = currentScene.elements.find((item) => item.kind === "image" && item.role === "background");
  const paper = paperPresets.find((p) => p.widthMm === currentScene.page.widthMm && p.heightMm === currentScene.page.heightMm);
  const canInteract = !sending && !disabled && !uploading;
  const interrupted = !!active && !active.job && !sending;
  const canChangePaper = canInteract && !showingCandidate && !currentScene.elements.some((item) => item.locked);
  const canSelectReferences = canInteract && !interrupted;
  const canUploadReference = canSelectReferences && references.length < 3;
  const selectedReferenceIds = references.filter((file) => file.selected).map((file) => file.id);
  const canSubmit = !!nextPrompt.trim() && canInteract && !waiting && !interrupted;
  // A background retry may change the paper color and decorative image only.
  const currentLayout = preservedLayout(currentScene);
  const changedLayout = !!active?.backgroundOnly && !!proposal && !stale
    && replaceEqualDeep(currentLayout, preservedLayout(proposal.scene)) !== currentLayout;
  const canApply = !!proposal && !stale && !changedLayout && canInteract;
  const partialLayout = !!proposal && (result?.status === "partiallySucceeded" || !!proposal.warning);
  const canRetryBackground = canInteract && !waiting && !interrupted && (!partialLayout || canApply);

  function send() {
    if (!canSubmit) return;
    const targetElementIds = mode === "revise" && selected ? [selected] : [];
    const referenceFileIds = mode === "generate" ? selectedReferenceIds : [];
    void submit({ mode, prompt: nextPrompt, targetElementIds, referenceFileIds });
  }

  function retryBackground() {
    if (!canRetryBackground) return;
    const layout = partialLayout && proposal ? proposal : undefined;
    const background = layout?.scene.elements.find((item) => item.kind === "image" && item.role === "background");
    const id = background?.id ?? savedBackground?.id;
    const design = active?.request.prompt ?? prompt;
    void submit({
      mode: "revise", prompt: t("ai.backgroundInstruction", { design }).slice(0, 2000),
      targetElementIds: id ? [id] : [], referenceFileIds: selectedReferenceIds,
    }, undefined, true, layout);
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
        onClick={() => void submit(active.request, active, active.backgroundOnly)}>{t("ai.retry")}</Button>}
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
      {outcome.elementIds.map((id) => <Button key={id} size="sm" variant="outline" disabled={!canInteract}
        onClick={() => { if (active) void submit({ ...active.request, targetElementIds: [id] }); }}>{id}</Button>)}
    </div>}
    {partialLayout && <div className="space-y-2"><p role="status">{proposal?.warning || t("ai.partial")}</p>
      <Button size="sm" variant="outline" disabled={!canRetryBackground} onClick={retryBackground}>{t("ai.keepRetry")}</Button>
    </div>}
    {proposal && <div className="space-y-2 text-sm">
      <p>{t("ai.changed", { elements: proposal.changedElementIds.join(", ") })}</p>
      {changedLayout && <p role="alert">{t("ai.layoutChanged")}</p>}
      {stale && <p role="status">{t("ai.stale")}</p>}
      <div className="flex flex-wrap gap-2">
        <Button size="sm" variant="outline" aria-pressed={showingCandidate}
          onClick={() => preview(showingCandidate ? null : proposal)}>{t(showingCandidate ? "ai.original" : "ai.preview")}</Button>
        <Button size="sm" disabled={!canApply} onClick={async () => {
          if (await apply(proposal)) finish(t("ai.applied", { elements: proposal.changedElementIds.join(", ") }));
          else preview(null);
        }}>{t("ai.apply")}</Button>
      </div>
    </div>}
    {active && !sending && <Button variant="ghost" size="sm" disabled={disabled}
      onClick={() => finish(t("ai.dismissed"))}>{t("ai.discard")}</Button>}
    </div>
    <form className="m-3 mt-0 rounded-xl border bg-background p-2.5 focus-within:border-primary" onSubmit={(event) => { event.preventDefault(); send(); }}>
      <label className="flex items-center justify-between gap-2 text-xs">{t("ai.mode")}
        <select className="rounded border bg-background p-1" value={mode} disabled={!canInteract}
          onChange={(event) => setMode(event.target.value === "generate" ? "generate" : "revise")}>
          <option value="revise">{t("ai.editMode")}</option><option value="generate">{t("ai.generate")}</option>
        </select>
      </label>
      {mode === "generate" && <div className="my-2 space-y-1">
        <label className="block text-xs">{t("paper.format")}
          <select className="block max-w-full rounded border bg-background p-1" value={paper?.id ?? ""} disabled={!canChangePaper}
            onChange={(event) => onPaperChange(event.target.value)}>
            {!paper && <option value="">{t("paper", currentScene.page)}</option>}
            {paperPresets.map((preset) => <option key={preset.id} value={preset.id}>{t(preset.label, preset)}</option>)}
          </select>
        </label>
        <AssetUpload draftId={draftId} assetRole="reference" scope={scope} disabled={!canUploadReference} onBusy={setUploading}
          onAvailable={(id, name) => setReferences((files) => [...files, { id, name, selected: true }])} />
        {references.map((file) => <div key={file.id} className="flex items-center justify-between gap-2 text-xs">
          <label><input type="checkbox" disabled={!canSelectReferences} checked={file.selected} onChange={() => setReferences((files) =>
            files.map((entry) => entry.id === file.id ? { ...entry, selected: !entry.selected } : entry))} /> {file.name}</label>
          <button type="button" disabled={!canSelectReferences} onClick={() => setReferences((files) => files.filter((entry) => entry.id !== file.id))}>{t("asset.remove")}</button>
        </div>)}
      </div>}
      {(savedBackground || mode === "generate") && !partialLayout && <Button type="button" size="sm" variant="link" disabled={!canRetryBackground}
        onClick={retryBackground}>{t(savedBackground?.locked ? "ai.unlockBackground" : "ai.background")}</Button>}
      <label className="sr-only" htmlFor="revision-prompt">{t("ai.heading")}</label>
      <textarea id="revision-prompt" maxLength={2000} ref={input} rows={2} className="block w-full resize-none bg-transparent p-1 text-sm focus:outline-none"
        placeholder={t("ai.compose")} value={prompt} onChange={(event) => setPrompt(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) { event.preventDefault(); send(); }
        }} />
      <div className="flex items-center justify-between gap-1">
        <span className="flex min-w-0 items-center gap-1 text-xs text-muted-foreground"><MousePointer2 className="size-3 shrink-0" aria-hidden />
          <span className="truncate">{selected ?? t("ai.wholeDraft")}</span></span>
        <Button size="sm" type="submit" disabled={!canSubmit}><ArrowUp aria-hidden />
          {t(mode === "generate" ? "ai.generate" : !prompt.trim() && proposal ? "ai.regenerate" : "ai.request")}</Button>
      </div>
    </form>
  </section>;
}
