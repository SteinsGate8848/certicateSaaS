import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { useAuth } from "@/auth/use-auth";
import { getFileDownloadUrl } from "@/api/files";
import { createBatch, createDraft, designPermission, viewPermission, listTemplates, listVersions, readBatch, readVersion, type TemplateSummary } from "@/api/certificate-studio";
import { StudioCanvas } from "./canvas";
import { useStudioSubmit } from "./use-studio-submit";
import "./studio.css";

export function TemplatesPage() {
  const { user, permissionsHydrated } = useAuth();
  const { templateId, versionId, batchId } = useParams();
  const { t } = useTranslation("studio");
  if (!permissionsHydrated || !user) return <p role="status">{t("loading")}</p>;
  if (!user.permissions.includes(viewPermission)) return <p role="alert">{t("templates.denied")}</p>;
  const canDesign = user.permissions.includes(designPermission);
  const scope = JSON.stringify(["templates", user.tenant, user.id]);
  if (batchId) return <BatchPreparation key={scope + batchId} batchId={batchId} scope={scope} />;
  if (templateId) return <VersionHistory key={scope + templateId} templateId={templateId} versionId={versionId} scope={scope} canDesign={canDesign} />;
  return <Library key={scope} scope={scope} canDesign={canDesign} />;
}

function PageButtons({ page, total, change, busy }: { page: number; total: number; change: (page: number) => void; busy: boolean }) {
  const { t } = useTranslation("studio");
  const canGoBack = !busy && page > 1;
  const canGoForward = !busy && page < total;
  if (total <= 1) return null;
  return <div className="flex items-center gap-2">
    <Button size="sm" variant="outline" disabled={!canGoBack} onClick={() => change(page - 1)}>{t("templates.previous")}</Button>
    <span>{t("templates.page", { page, total })}</span>
    <Button size="sm" variant="outline" disabled={!canGoForward} onClick={() => change(page + 1)}>{t("templates.next")}</Button>
  </div>;
}

function Thumbnail({ template, scope }: { template: TemplateSummary; scope: string }) {
  const thumbnail = useQuery({
    queryKey: ["studio-image", scope, template.thumbnailFileId],
    queryFn: () => getFileDownloadUrl(template.thumbnailFileId!, { inline: true }), enabled: !!template.thumbnailFileId,
    refetchInterval: (query) => query.state.data ? Math.max(1000, Date.parse(query.state.data.expiresAt) - Date.now() - 5000) : false,
  });
  const version = useQuery({
    queryKey: ["template-version", scope, template.latestVersionId], queryFn: () => readVersion(template.latestVersionId),
    enabled: !template.thumbnailFileId || thumbnail.isError,
  });
  return <div aria-hidden className="studio-stage h-32 rounded bg-muted" inert>
    {thumbnail.data ? <img className="h-28 w-full object-contain" alt="" src={thumbnail.data.url} /> :
      version.data && <StudioCanvas scope={scope} scene={version.data.scene} readOnly changed={[]} onSelect={() => {}} onMove={() => {}} />}
  </div>;
}

function Library({ scope, canDesign }: { scope: string; canDesign: boolean }) {
  const { t } = useTranslation("studio");
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState({ search: "", page: 1 });
  const templates = useQuery({
    queryKey: ["certificate-templates", scope, filter], queryFn: () => listTemplates(filter.search, filter.page),
    placeholderData: keepPreviousData,
  });
  const data = templates.data;
  return <main className="space-y-4">
    <header className="flex flex-wrap items-center justify-between gap-3"><h1 className="text-2xl font-semibold">{t("templates.title")}</h1>
      {canDesign && <Button asChild><Link to="/studio">{t("create")}</Link></Button>}</header>
    <form className="flex max-w-lg items-end gap-2" onSubmit={(event) => { event.preventDefault(); setFilter({ search: search.trim(), page: 1 }); }}>
      <label className="grow">{t("templates.nameFilter")}<Input value={search} onChange={(event) => setSearch(event.target.value)} /></label>
      <Button variant="outline" type="submit">{t("templates.search")}</Button>
    </form>
    {templates.error && <p role="alert">{templates.error.message} <Button variant="link" onClick={() => void templates.refetch()}>{t("retry")}</Button></p>}
    {!data && !templates.error && <p role="status">{t("loading")}</p>}
    {data && !data.items.length && <p role="status">{t(filter.search ? "templates.noMatches" : "templates.empty")}</p>}
    {data && <><ul className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
      {data.items.map((item) => <li key={item.templateId}><Link className="block space-y-2 rounded-lg border p-3"
        to={`/templates/${encodeURIComponent(item.templateId)}/${encodeURIComponent(item.latestVersionId)}`}>
        <Thumbnail scope={scope} template={item} /><strong>{item.name}</strong>
        <p className="text-sm text-muted-foreground">{t("templates.version", { number: item.versionNumber })} · <time dateTime={item.updatedAt}>{new Date(item.updatedAt).toLocaleString()}</time></p>
      </Link></li>)}
    </ul><PageButtons page={data.pageNumber} total={data.totalPages} busy={templates.isFetching}
      change={(page) => setFilter({ ...filter, page })} /></>}
  </main>;
}

function VersionHistory({ templateId, versionId, scope, canDesign }: { templateId: string; versionId?: string; scope: string; canDesign: boolean }) {
  const { t } = useTranslation("studio");
  const [page, setPage] = useState(1);
  const versions = useQuery({ queryKey: ["certificate-templates", scope, templateId, page],
    queryFn: () => listVersions(templateId, page), placeholderData: keepPreviousData });
  // Switch the preview and its actions in the same click. Router transitions may still show the old version for a frame.
  const [selection, setSelection] = useState({ route: versionId, requested: versionId });
  if (selection.route !== versionId) setSelection({ route: versionId, requested: versionId });
  const selected = selection.requested ?? versions.data?.items[0]?.templateVersionId;
  return <main className="space-y-4">
    <Link className="underline" to="/templates">{t("templates.title")}</Link>
    <h1 className="text-2xl font-semibold">{t("templates.history")}</h1>
    {versions.error && <p role="alert">{versions.error.message} <Button variant="link" onClick={() => void versions.refetch()}>{t("retry")}</Button></p>}
    {!versions.data && !versions.error && <p role="status">{t("loading")}</p>}
    {versions.data && <><nav className="flex flex-wrap gap-2" aria-label={t("templates.history")}>
      {versions.data.items.map((version) => <Button asChild variant={version.templateVersionId === selected ? "soft" : "outline"} key={version.templateVersionId}>
        <Link to={`/templates/${encodeURIComponent(templateId)}/${encodeURIComponent(version.templateVersionId)}`}
          aria-current={selected === version.templateVersionId ? "page" : undefined} onClick={(event) => {
            if (!event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey && event.button === 0) {
              setSelection({ route: versionId, requested: version.templateVersionId });
            }
          }}>{t("templates.version", { number: version.versionNumber })}</Link>
      </Button>)}</nav>
      {!versions.data.items.length && <p>{t("templates.empty")}</p>}
      <PageButtons page={versions.data.pageNumber} total={versions.data.totalPages} busy={versions.isFetching} change={setPage} /></>}
    {selected && <VersionDetail key={selected} templateId={templateId} versionId={selected} scope={scope} canDesign={canDesign} />}
  </main>;
}

function VersionDetail({ templateId, versionId, scope, canDesign }: { templateId: string; versionId: string; scope: string; canDesign: boolean }) {
  const { t } = useTranslation("studio");
  const navigate = useNavigate();
  const version = useQuery({ queryKey: ["template-version", scope, versionId], queryFn: () => readVersion(versionId) });
  const write = useStudioSubmit<{ action: "edit" | "batch"; templateVersionId: string; name: string }>(scope + versionId);
  if (!version.data) {
    if (version.error) return <p role="alert">{version.error.message} <Button variant="link" onClick={() => void version.refetch()}>{t("retry")}</Button></p>;
    return <p role="status">{t("loading")}</p>;
  }
  const snapshot = version.data;
  if (snapshot.templateId !== templateId) return <p role="alert">{t("templates.missing")}</p>;
  function editCopy() {
    void write.submit({ action: "edit", templateVersionId: snapshot.templateVersionId, name: snapshot.name }, async (request, key) => {
      const draft = await createDraft(key, request.templateVersionId);
      await navigate("/studio/" + encodeURIComponent(draft.draftId));
    });
  }
  function useTemplate() {
    void write.submit({ action: "batch", templateVersionId: snapshot.templateVersionId, name: snapshot.name }, async ({ name, templateVersionId }, key) => {
      const batch = await createBatch({ name, templateVersionId }, key);
      await navigate("/batches/" + encodeURIComponent(batch.batchId) + "/prepare");
    });
  }
  return <section className="space-y-3">
    <h2 className="font-semibold">{snapshot.name} · {t("templates.version", { number: snapshot.versionNumber })}</h2>
    <div className="studio-stage h-80"><StudioCanvas scope={scope} scene={snapshot.scene} readOnly changed={[]} /></div>
    {canDesign && <div className="flex gap-2"><Button disabled={write.pending} onClick={useTemplate}>{t("templates.use")}</Button>
      <Button variant="outline" disabled={write.pending} onClick={editCopy}>{t("templates.edit")}</Button></div>}
    {write.error && <p role="alert">{write.error}</p>}
  </section>;
}

function BatchPreparation({ batchId, scope }: { batchId: string; scope: string }) {
  const { t } = useTranslation("studio");
  const batch = useQuery({ queryKey: ["certificate-batch", scope, batchId], queryFn: () => readBatch(batchId) });
  if (!batch.data) {
    if (batch.error) return <p role="alert">{batch.error.message} <Button variant="link" onClick={() => void batch.refetch()}>{t("retry")}</Button></p>;
    return <p role="status">{t("loading")}</p>;
  }
  return <main className="space-y-3"><h1 className="text-2xl font-semibold">{t("batch.prepare")}</h1>
    <h2>{batch.data.name}</h2><p>{t("batch.version", { id: batch.data.templateVersionId })}</p>
    <Link className="underline" to="/templates">{t("templates.title")}</Link>
  </main>;
}
