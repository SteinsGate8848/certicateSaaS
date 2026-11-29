import { useRef, useState } from "react";
import { Link } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { listVersions, publishDraft, readVersion, type Draft, type PublishRequest } from "@/api/certificate-studio";
import { ApiRequestError } from "@/lib/api-client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { useStudioSubmit } from "./use-studio-submit";

export function PublishTemplate({ scope, draft, disabled, flush, reportConflict }: {
  scope: string; draft: Draft; disabled: boolean; flush: () => Promise<Draft>; reportConflict: (cause: unknown) => void;
}) {
  const { t } = useTranslation("studio");
  const cache = useQueryClient();
  const [versionId, setVersionId] = useState(() => sessionStorage.getItem(scope + ".published") ?? draft.fromTemplateVersionId);
  const source = useQuery({
    queryKey: ["template-version", scope, versionId], queryFn: () => readVersion(versionId!), enabled: !!versionId,
  });
  const [name, setName] = useState(() => sessionStorage.getItem(scope + ".name"));
  const [conflict, setConflict] = useState(false);
  const [preparing, setPreparing] = useState(false);
  const [error, setError] = useState("");
  const locked = useRef(false);
  const write = useStudioSubmit<PublishRequest>(scope + ".publish");
  const templateName = (name ?? source.data?.name ?? "").trim();
  const canPublish = !!templateName && !disabled && !write.pending && !preparing;
  const canPublishVersion = canPublish && !!source.data && !conflict;
  function rememberVersion(id: string) {
    sessionStorage.setItem(scope + ".published", id);
    setVersionId(id);
    setConflict(false);
  }
  async function publish(newVersion: boolean) {
    if (locked.current || !canPublish || (newVersion && !canPublishVersion)) return;
    locked.current = true;
    setPreparing(true);
    setError("");
    try {
      const baseline = await flush();
      const input: PublishRequest = { name: templateName, expectedRevision: baseline.revision };
      if (newVersion && source.data) {
        input.templateId = source.data.templateId;
        input.expectedLatestVersionId = source.data.templateVersionId;
      }
      await write.submit(input, async (request, key) => {
        try {
          const version = await publishDraft(draft.draftId, request, key);
          rememberVersion(version.templateVersionId);
          await cache.invalidateQueries({ queryKey: ["certificate-templates"] });
        } catch (cause) {
          if (cause instanceof ApiRequestError && cause.status === 409) {
            if (cause.problem?.currentRevision != null) reportConflict(cause);
            if (cause.problem?.code === "TEMPLATE_VERSION_CONFLICT") setConflict(true);
          }
          throw cause;
        }
      });
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : String(cause));
    } finally {
      locked.current = false;
      setPreparing(false);
    }
  }
  async function loadLatest() {
    if (!source.data || locked.current) return;
    locked.current = true;
    setPreparing(true);
    setError("");
    try {
      const versions = await listVersions(source.data.templateId, 1);
      const latest = versions.items[0];
      if (latest) {
        rememberVersion(latest.templateVersionId);
        write.clearError();
      }
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : String(cause));
    } finally {
      locked.current = false;
      setPreparing(false);
    }
  }
  return <details className="rounded-md border px-3 py-1.5 text-sm">
    <summary className="cursor-pointer font-medium">{t("publish.heading")}</summary>
    <div className="my-2 flex flex-wrap items-end gap-2">
      <label>{t("publish.name")}<Input maxLength={160} value={name ?? source.data?.name ?? ""} disabled={preparing}
        onChange={(event) => { setName(event.target.value); sessionStorage.setItem(scope + ".name", event.target.value); }} /></label>
      <Button size="sm" disabled={!canPublish} onClick={() => void publish(false)}>{t(versionId ? "publish.copy" : "publish.first")}</Button>
      {versionId && <Button size="sm" disabled={!canPublishVersion} onClick={() => void publish(true)}>{t("publish.version")}</Button>}
      {source.data && <Link className="underline" to={`/templates/${encodeURIComponent(source.data.templateId)}/${encodeURIComponent(source.data.templateVersionId)}`}>
        {t("templates.version", { number: source.data.versionNumber })}</Link>}
    </div>
    {versionId && !source.data && (source.error
      ? <p role="alert">{source.error.message} <Button size="sm" variant="link" onClick={() => void source.refetch()}>{t("retry")}</Button></p>
      : <p role="status">{t("loading")}</p>)}
    {(error || write.error) && <p role="alert">{error || write.error}</p>}
    {conflict && <div role="alert">{t("publish.conflict")} <Button size="sm" variant="link" disabled={preparing}
      onClick={() => void loadLatest()}>{t("publish.latest")}</Button></div>}
  </details>;
}
