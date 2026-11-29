import { useEffect, useRef, useState } from "react";
import { Link, Navigate, useLocation, useNavigate, useParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { FilePlus2 } from "lucide-react";
import { useAuth } from "@/auth/use-auth";
import { createDraft, designPermission, readDraft, saveDraft, type Draft } from "@/api/certificate-studio";
import { Button } from "@/components/ui/button";
import { useFileUpload } from "@/hooks/use-file-upload";
import { StudioCanvas } from "./canvas";
import { demoSignature, paperPresets, sampleScene } from "./sample";
import { ApiRequestError } from "@/lib/api-client";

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
  const [presetId, setPresetId] = useState<string>(paperPresets[0].id);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const key = useRef<string | null>(null);
  const creating = useRef(false);
  const lastDraft = localStorage.getItem(scope + ".last");
  useEffect(() => {
    if (unavailableId && localStorage.getItem(scope + ".last") === unavailableId) {
      localStorage.removeItem(scope + ".last");
    }
  }, [scope, unavailableId]);
  /** Creates a blank draft, remembers the chosen format for this tab and opens its initialization route. */
  async function openNew() {
    if (creating.current) return;
    creating.current = true;
    setBusy(true);
    setError("");
    try {
      key.current ??= crypto.randomUUID();
      const draft = await createDraft(key.current);
      sessionStorage.setItem(scope + draft.draftId + ".sample", `${draft.revision}:${presetId}`);
      await navigate("/studio/" + encodeURIComponent(draft.draftId));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : t("load.error"));
    } finally {
      creating.current = false;
      setBusy(false);
    }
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
  const uploadOptions = { ownerType: "CertificateDraft", ownerId: initial.draftId, category: "certificate-signature" };
  const { upload } = useFileUpload(uploadOptions);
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
  return <section className="space-y-4">
    <Link to="/studio">{t("title")}</Link>
    <h1 className="text-xl font-semibold">{t("draft")}</h1>
    <p role="status">{t("saved")} · {t("revision", { number: draft.revision })}</p>
    <StudioCanvas scene={draft.scene} scope={scope} />
  </section>;
}
