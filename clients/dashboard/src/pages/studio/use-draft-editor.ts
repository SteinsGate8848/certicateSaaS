import { useCallback, useEffect, useRef, useState } from "react";
import { replaceEqualDeep } from "@tanstack/react-query";
import { readDraft, saveDraft, type Draft, type Proposal, type Scene } from "@/api/certificate-studio";
import { ApiRequestError } from "@/lib/api-client";

type SaveStatus = "saved" | "dirty" | "saving" | "failed" | "conflict";

export function useDraftEditor(initial: Draft) {
  const saved = useRef(initial);
  const latest = useRef(initial.scene);
  const undoHistory = useRef<Scene[]>([]);
  const redoHistory = useRef<Scene[]>([]);
  const timer = useRef<number | undefined>(undefined);
  const unconfirmed = useRef<Scene | null>(null);
  const pending = useRef<Promise<void> | null>(null);
  const failure = useRef<unknown>(null);
  const [scene, setScene] = useState(initial.scene);
  const [revision, setRevision] = useState(initial.revision);
  const [status, setStatus] = useState<SaveStatus>("saved");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const exclusive = useRef(false);

  function report(cause: unknown) {
    failure.current = cause;
    setError(cause instanceof Error ? cause.message : String(cause));
    setStatus(cause instanceof ApiRequestError && cause.status === 409 ? "conflict" : "failed");
  }

  const flush = useCallback(async function flush(): Promise<Draft> {
    window.clearTimeout(timer.current);
    if (failure.current) throw failure.current;
    if (pending.current) {
      await pending.current;
      return flush();
    }
    // Only one writer advances the baseline. Edits made during the PUT stay in latest.
    const write = async () => {
      while (latest.current !== saved.current.scene) {
        const snapshot = latest.current;
        setStatus("saving");
        unconfirmed.current = snapshot;
        const result = await saveDraft(initial.draftId, saved.current.revision, snapshot);
        unconfirmed.current = null;
        saved.current = result;
        setRevision(result.revision);
        if (latest.current === snapshot) {
          latest.current = result.scene;
          setScene(result.scene);
        }
      }
      setStatus("saved");
    };
    pending.current = write().catch((cause: unknown) => { report(cause); throw cause; })
      .finally(() => { pending.current = null; });
    await pending.current;
    return saved.current;
  }, [initial.draftId]);

  function queue(next: Scene) {
    latest.current = next;
    setScene(next);
    if (failure.current) return;
    setError("");
    setStatus(pending.current ? "saving" : "dirty");
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => { void flush().catch(() => {}); }, 450);
  }

  function edit(update: Scene | ((current: Scene) => Scene)) {
    if (exclusive.current) return;
    const next = typeof update === "function" ? update(latest.current) : update;
    if (next === latest.current) return;
    undoHistory.current.push(latest.current);
    redoHistory.current = [];
    queue(next);
  }

  function undo() {
    if (exclusive.current) return;
    const previous = undoHistory.current.pop();
    if (!previous) return;
    redoHistory.current.push(latest.current);
    queue(previous);
  }

  function redo() {
    if (exclusive.current) return;
    const next = redoHistory.current.pop();
    if (!next) return;
    undoHistory.current.push(latest.current);
    queue(next);
  }

  // Apply and explicit reload own the baseline until the server replies.
  async function replaceFromServer(proposal?: Proposal) {
    if (exclusive.current || pending.current) return false;
    if (proposal && (failure.current || latest.current !== saved.current.scene || saved.current.revision !== proposal.baseRevision)) return false;
    exclusive.current = true;
    setBusy(true);
    window.clearTimeout(timer.current);
    try {
      if (proposal) setStatus("saving");
      const result = proposal
        ? await saveDraft(initial.draftId, proposal.baseRevision, proposal.scene, proposal.candidateId)
        : await readDraft(initial.draftId);
      if (proposal) undoHistory.current.push(saved.current.scene);
      else undoHistory.current = [];
      redoHistory.current = [];
      saved.current = result;
      latest.current = result.scene;
      unconfirmed.current = null;
      failure.current = null;
      setScene(result.scene);
      setRevision(result.revision);
      setError("");
      setStatus("saved");
      return true;
    } catch (cause) {
      if (proposal || (cause instanceof ApiRequestError && cause.status === 409)) {
        report(cause);
      } else {
        // A failed reload leaves the conflict and local edits in force.
        setError(cause instanceof Error ? cause.message : String(cause));
      }
      return false;
    } finally {
      exclusive.current = false;
      setBusy(false);
    }
  }

  async function retry() {
    if (status !== "failed" || exclusive.current || pending.current) return;
    // A lost Apply response might already have advanced the server revision.
    if (latest.current === saved.current.scene) {
      void replaceFromServer();
      return;
    }
    exclusive.current = true;
    setBusy(true);
    try {
      // Reconcile an unanswered PUT before resending. Keep edits made after that snapshot.
      const snapshot = unconfirmed.current;
      if (snapshot) {
        const server = await readDraft(initial.draftId);
        if (server.revision === saved.current.revision + 1 && replaceEqualDeep(snapshot, server.scene) === snapshot) {
          saved.current = server;
          setRevision(server.revision);
          if (latest.current === snapshot) {
            latest.current = server.scene;
            setScene(server.scene);
          }
        }
      }
      failure.current = null;
      setError("");
      await flush();
    } catch (cause) {
      report(cause);
    } finally {
      exclusive.current = false;
      setBusy(false);
    }
  }

  useEffect(() => {
    const warnIfDirty = (event: BeforeUnloadEvent) => {
      if (latest.current !== saved.current.scene || pending.current || exclusive.current) event.preventDefault();
    };
    window.addEventListener("beforeunload", warnIfDirty);
    return () => {
      window.removeEventListener("beforeunload", warnIfDirty);
      window.clearTimeout(timer.current);
      if (latest.current !== saved.current.scene) void flush().catch(() => {});
    };
  }, [flush]);

  return {
    scene, revision, status, error, busy, canUndo: undoHistory.current.length > 0, canRedo: redoHistory.current.length > 0,
    edit, undo, redo, flush, retry, replaceFromServer, reportConflict: report,
  };
}
