import { useCallback, useEffect, useEffectEvent, useRef, useState } from "react";
import { Link, Navigate, useLocation, useNavigate, useParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { ChevronRight, FilePlus2, Image as ImageIcon, Layers, Redo2, ScanText, SlidersHorizontal, Type, Undo2 } from "lucide-react";
import { useAuth } from "@/auth/use-auth";
import { createDraft, designPermission, readDraft, saveDraft, type Draft, type Proposal, type SceneElement } from "@/api/certificate-studio";
import { Button } from "@/components/ui/button";
import { useCertificateUpload } from "./use-certificate-upload";
import { useStudioSubmit } from "./use-studio-submit";
import { StudioCanvas } from "./canvas";
import { AssetUpload } from "./asset-upload";
import { PublishTemplate } from "./publish-template";
import { Inspector } from "./inspector";
import { RevisionPanel } from "./revision-panel";
import { demoSignature, paperPresets, sampleScene } from "./sample";
import { ApiRequestError } from "@/lib/api-client";
import { useDraftEditor } from "./use-draft-editor";
import "./studio.css";

export function StudioPage() {
  const { user, permissionsHydrated } = useAuth();
  const { draftId } = useParams();
  const { t } = useTranslation("studio");
  if (!permissionsHydrated || !user) return <p role="status">{t("loading")}</p>;
  if (!user.permissions.includes(designPermission)) return <p role="alert">{t("denied")}</p>;
  const scope = JSON.stringify(["studio", user.tenant, user.id]);
  return draftId ? <OpenDraft key={scope + draftId} id={draftId} scope={scope} /> : <StudioHome key={scope} scope={scope} />;
}

/** Shows paper presets and the last accessible draft saved for the signed-in user and tenant. */
function StudioHome({ scope }: { scope: string }) {
  const { t } = useTranslation("studio");
  const navigate = useNavigate();
  const location = useLocation();
  const unavailableId = location.state?.unavailableDraftId;
  const [presetId, setPresetId] = useState<string>(() => sessionStorage.getItem(scope + ".newPreset") ?? paperPresets[0].id);
  const { pending: busy, error, submit } = useStudioSubmit(scope + ".create");
  const lastDraft = localStorage.getItem(scope + ".last");
  useEffect(() => {
    if (unavailableId && localStorage.getItem(scope + ".last") === unavailableId) {
      localStorage.removeItem(scope + ".last");
    }
  }, [scope, unavailableId]);
  /** Creates a blank draft, remembers the chosen format for this tab and opens its initialization route. */
  async function openNew() {
    sessionStorage.setItem(scope + ".newPreset", presetId);
    await submit({}, async (_input, key) => {
      const draft = await createDraft(key);
      sessionStorage.setItem(scope + draft.draftId + ".sample", `${draft.revision}:${presetId}`);
      sessionStorage.removeItem(scope + ".newPreset");
      await navigate("/studio/" + encodeURIComponent(draft.draftId));
    });
  }
  return <main className="space-y-5">
    <h1 className="text-3xl font-semibold">{t("title")}</h1>
    {unavailableId && <p role="status">{t("load.unavailable")}</p>}
    <label className="block w-fit text-sm font-medium">{t("paper.format")}
      <select className="mt-1 block h-9 rounded-md border bg-background px-2" value={presetId} disabled={busy}
        onChange={(event) => setPresetId(event.target.value)}>
        {paperPresets.map((preset) => <option key={preset.id} value={preset.id}>{t(preset.label, preset)}</option>)}
      </select>
    </label>
    <div className="flex flex-wrap gap-2">
      <Button disabled={busy} onClick={() => void openNew()}><FilePlus2 />{t("create")}</Button>
      <Button asChild variant="outline"><Link to="/templates">{t("templates.title")}</Link></Button>
      {lastDraft && lastDraft !== unavailableId && <Button asChild variant="outline"><Link to={"/studio/" + encodeURIComponent(lastDraft)}>{t("resume")}</Link></Button>}
    </div>
    {error && <p role="alert">{error}</p>}
  </main>;
}

/** Loads a route ID under the current user scope. A missing draft returns to the studio home; a failed connection offers retry. */
function OpenDraft({ id, scope }: { id: string; scope: string }) {
  const { t } = useTranslation("studio");
  const draft = useQuery({ queryKey: ["studio", scope, id], queryFn: () => readDraft(id), staleTime: 0, gcTime: 0, retry: false });
  useEffect(() => { if (draft.data) localStorage.setItem(scope + ".last", id); }, [draft.data, id, scope]);
  if (!draft.data) {
    if (draft.error instanceof ApiRequestError && draft.error.status === 404 && draft.error.problem?.code === "DRAFT_NOT_FOUND") {
      return <Navigate to="/studio" replace state={{ unavailableDraftId: id }} />;
    }
    if (draft.error) return <div role="alert">{draft.error.message} <Button variant="outline" onClick={() => void draft.refetch()}>{t("retry")}</Button></div>;
    return <p role="status">{t("loading")}</p>;
  }
  return <InitializeDraft initial={draft.data} scope={scope + id} />;
}

/** Seeds a new draft only in the tab that created it. Existing drafts open at their saved revision. */
function InitializeDraft({ initial, scope }: { initial: Draft; scope: string }) {
  const { t } = useTranslation("studio");
  const [draft, setDraft] = useState(initial);
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const [initializing, setInitializing] = useState(() => !!sessionStorage.getItem(scope + ".sample"));
  const running = useRef(false);
  const { upload } = useCertificateUpload(scope, initial.draftId, "signature");
  const uploadRef = useRef(upload);
  useEffect(() => { uploadRef.current = upload; }, [upload]);

  useEffect(() => {
    if (!initializing || running.current) return;
    running.current = true;
    async function initialize() {
      try {
        // Only the tab that created this blank revision may seed it. Recheck after a failed PUT.
        let current = attempt ? await readDraft(initial.draftId) : initial;
        const [markedRevision, presetId] = (sessionStorage.getItem(scope + ".sample") ?? "").split(":");
        if (current.revision === Number(markedRevision) && !current.scene.elements.length && !current.scene.fields.length) {
          let fileId = sessionStorage.getItem(scope + ".signature");
          if (!fileId) {
            const asset = await uploadRef.current(await demoSignature());
            if (asset.status !== "Available" || asset.scanStatus !== 1) throw new Error(t("image.unavailable"));
            fileId = asset.id;
            sessionStorage.setItem(scope + ".signature", fileId);
          }
          current = await saveDraft(current.draftId, current.revision, sampleScene(current, fileId, presetId));
        }
        setDraft(current);
        sessionStorage.removeItem(scope + ".signature");
        sessionStorage.removeItem(scope + ".sample");
        setInitializing(false);
      } catch (cause) {
        setError(cause instanceof Error ? cause.message : t("load.error"));
      } finally {
        running.current = false;
      }
    }
    void initialize();
  }, [attempt, initializing, initial, scope, t]);
  if (initializing) return <div className="space-y-2">
    <p role="status">{t("initializing")}</p>
    {error && <div role="alert">{error} <Button variant="outline" onClick={() => { setError(""); setAttempt((n) => n + 1); }}>{t("retry")}</Button></div>}
  </div>;
  return <DraftWorkspace initial={draft} scope={scope} />;
}

function DraftWorkspace({ initial, scope }: { initial: Draft; scope: string }) {
  const { t } = useTranslation("studio");
  const editor = useDraftEditor(initial);
  const workspace = useRef<HTMLDivElement>(null);
  const [selected, setSelected] = useState<string>();
  const [proposal, setProposal] = useState<Proposal | null>(null);
  const preview = useCallback((next: Proposal | null) => setProposal(next), []);
  const scene = proposal?.scene ?? editor.scene;
  const element = scene.elements.find((item) => item.id === selected);
  const [assetBusy, setAssetBusy] = useState(false);
  const readOnly = !!proposal || editor.busy || assetBusy;
  const replaceableImage = element?.kind === "image" && element.role !== "background" && !element.locked ? element : undefined;
  const missingImages = (["logo", "signature"] as const).filter((role) =>
    !scene.elements.some((entry) => entry.kind === "image" && entry.role === role));
  const blocked = editor.status === "conflict" || editor.status === "failed";
  const canUndo = editor.canUndo && !readOnly;
  const canRedo = editor.canRedo && !readOnly;
  const canPublish = !readOnly && !blocked;
  const canRequestEdit = !editor.busy && !assetBusy && !blocked;
  const usesCommandKey = /Mac|iPhone|iPad|iPod/.test(navigator.platform);
  const undoShortcut = usesCommandKey ? "⌘Z" : "Ctrl+Z";
  const redoShortcut = usesCommandKey ? "⇧⌘Z" : "Ctrl+Y";

  const handleHistoryShortcut = useEffectEvent((event: KeyboardEvent) => {
    const hasModifier = usesCommandKey ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey;
    if (!hasModifier || event.altKey || event.isComposing || event.repeat || event.defaultPrevented) return;

    // Text inputs own their native undo history. Shell controls and dialogs own their shortcuts too.
    const target = event.target;
    if (!(target instanceof Element) || (target !== document.body && !workspace.current?.contains(target))) return;
    if (target.closest('input, textarea, select, [contenteditable]:not([contenteditable="false"]), [role="textbox"], dialog, [role="dialog"], [role="alertdialog"]')) return;

    const key = event.key.toLowerCase();
    const wantsUndo = key === "z" && !event.shiftKey;
    const wantsRedo = (key === "z" && event.shiftKey) || (!usesCommandKey && key === "y" && !event.shiftKey);
    if (wantsUndo && canUndo) {
      event.preventDefault();
      editor.undo();
    } else if (wantsRedo && canRedo) {
      event.preventDefault();
      editor.redo();
    }
  });
  useEffect(() => {
    document.addEventListener("keydown", handleHistoryShortcut);
    return () => document.removeEventListener("keydown", handleHistoryShortcut);
  }, []);

  async function prepareBackground() {
    await editor.flush();
    // The server requires unlocking in a separate saved revision before changing a decoration.
    editor.edit((current) => {
      const background = current.elements.find((item) => item.kind === "image" && item.role === "background");
      if (!background?.locked) return current;
      return { ...current, elements: current.elements.map((item) => item.id === background.id ? { ...item, locked: false } : item) };
    });
    return editor.flush();
  }
  function changePaper(presetId: string) {
    const preset = paperPresets.find((item) => item.id === presetId);
    if (!preset || readOnly || blocked || editor.scene.elements.some((item) => item.locked)) return;
    editor.edit((current) => {
      const scaleX = preset.widthMm / current.page.widthMm;
      const scaleY = preset.heightMm / current.page.heightMm;
      return { ...current, page: { ...current.page, widthMm: preset.widthMm, heightMm: preset.heightMm },
        elements: current.elements.map((item) => {
          const [x, y, w, h] = item.boxMm;
          const fit = Math.min(scaleX, scaleY);
          const width = w * (item.kind === "image" ? fit : scaleX);
          const height = h * (item.kind === "image" ? fit : scaleY);
          return { ...item, boxMm: [x * scaleX, y * scaleY, width, height] };
        }),
      };
    });
  }
  function changeElement(next: SceneElement) {
    if (readOnly || next.locked) return;
    editor.edit({ ...editor.scene, elements: editor.scene.elements.map((item) => item.id === next.id ? next : item) });
  }
  const paper = paperPresets.find(({ widthMm, heightMm }) => widthMm === scene.page.widthMm && heightMm === scene.page.heightMm);
  return <div ref={workspace} className="studio-workspace">
    <header className="flex flex-wrap items-center justify-between gap-3">
      <div className="flex flex-wrap items-center gap-2"><Link className="text-sm text-muted-foreground hover:underline" to="/studio">{t("title")}</Link>
        <ChevronRight className="size-4 text-muted-foreground" aria-hidden />
        <h1 className="text-lg font-semibold">{t("draft")}</h1></div>
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <span role="status" className="tabular-nums">{t(editor.status)} · {t("revision", { number: editor.revision })}</span>
        <Button variant="outline" size="sm" disabled={!canUndo} onClick={editor.undo}
          title={undoShortcut} aria-keyshortcuts={usesCommandKey ? "Meta+Z" : "Control+Z"}>
          <Undo2 />{t("undo")}<kbd aria-hidden className="hidden text-xs text-muted-foreground lg:inline">{undoShortcut}</kbd>
        </Button>
        <Button variant="outline" size="sm" disabled={!canRedo} onClick={editor.redo}
          title={usesCommandKey ? redoShortcut : "Ctrl+Y / Ctrl+Shift+Z"}
          aria-keyshortcuts={usesCommandKey ? "Meta+Shift+Z" : "Control+Y Control+Shift+Z"}>
          <Redo2 />{t("redo")}<kbd aria-hidden className="hidden text-xs text-muted-foreground lg:inline">{redoShortcut}</kbd>
        </Button>
      </div>
    </header>
    {blocked && <div role="alert" className="space-x-2 rounded-md border p-3 text-sm">
      {editor.status === "conflict" && <p>{t("conflict.detail")}</p>}
      {editor.error}
      {editor.status === "failed" && <Button variant="outline" size="sm" disabled={editor.busy} onClick={() => void editor.retry()}>{t("retry")}</Button>}
      <Button variant="outline" size="sm" disabled={editor.busy} onClick={async () => { if (await editor.replaceFromServer()) preview(null); }}>{t("reload")}</Button>
    </div>}
    {!blocked && editor.error && <p role="alert">{editor.error}</p>}
    <PublishTemplate scope={scope} draft={initial} disabled={!canPublish} flush={editor.flush} reportConflict={editor.reportConflict} />
    <div className="studio-panels rounded-xl border bg-card shadow-sm">
      <RevisionPanel scope={scope} draftId={initial.draftId} selected={selected} revision={editor.revision}
        currentScene={editor.scene} prepareBackground={prepareBackground} onPaperChange={changePaper}
        saved={editor.status === "saved"} disabled={!canRequestEdit} flush={editor.flush} apply={editor.replaceFromServer}
        preview={preview} showingCandidate={!!proposal} reportConflict={editor.reportConflict} />
      <section className="studio-preview" aria-label={t("preview")}>
        <div className="flex items-center justify-between gap-2 border-b px-4 py-3 text-sm">
          <h2 className="flex items-center gap-2 font-semibold"><ScanText className="size-4" aria-hidden />{t(proposal ? "ai.candidate" : "preview")}</h2>
          <span className="text-xs tabular-nums text-muted-foreground">{paper ? t(paper.label, paper) : t("paper", scene.page)}</span>
        </div>
        <div className="studio-stage"><StudioCanvas scene={scene} selected={selected} changed={proposal?.changedElementIds ?? []}
          readOnly={readOnly} scope={scope} onSelect={setSelected} onMove={(id, boxMm) => {
            const item = editor.scene.elements.find((part) => part.id === id);
            if (item) changeElement({ ...item, boxMm });
          }} /></div>
      </section>
      <section className="studio-controls" aria-label={t("properties")}>
        <div className="studio-layers">
          <h2 className="studio-panel-heading"><Layers aria-hidden />{t("elements")}</h2>
          {scene.elements.map((item) => {
            const Icon = item.kind === "image" ? ImageIcon : item.kind === "field" ? ScanText : Type;
            return <Button key={item.id} size="sm" className="w-full justify-start"
              variant={selected === item.id ? "soft" : "ghost"} aria-pressed={selected === item.id}
              onClick={() => setSelected(selected === item.id ? undefined : item.id)}><Icon aria-hidden />{item.id}</Button>;
          })}
        </div>
        <div className="studio-properties">
          <h2 className="studio-panel-heading"><SlidersHorizontal aria-hidden />{t("properties")}</h2>
          {replaceableImage && <AssetUpload scope={scope} draftId={initial.draftId} assetRole={replaceableImage.role === "logo" ? "logo" : "signature"}
            disabled={readOnly} onBusy={setAssetBusy} onAvailable={(fileAssetId) => editor.edit((current) => ({
              ...current, elements: current.elements.map((item) => item.id === replaceableImage.id && item.kind === "image" && !item.locked
                ? { ...item, fileAssetId } : item),
            }))} />}
          {!element && missingImages.map((role) => <AssetUpload key={role} scope={scope} draftId={initial.draftId} assetRole={role} adding
            disabled={readOnly} onBusy={setAssetBusy} onAvailable={(fileAssetId) => {
              const id = role + "-" + crypto.randomUUID();
              editor.edit((current) => ({ ...current, elements: [...current.elements, {
                id, kind: "image", role, locked: false, fit: "contain", fileAssetId,
                boxMm: [current.page.widthMm * .1, current.page.heightMm * .1, current.page.widthMm * .15, current.page.heightMm * .08],
              }] }));
              setSelected(id);
            }} />)}
          <Inspector element={element} page={scene.page} readOnly={readOnly} onChange={changeElement} />
        </div>
      </section>
    </div>
  </div>;
}
