/// <reference types="vite/client" />
import path from "node:path";
import { randomUUID } from "node:crypto";
import type { IncomingMessage } from "node:http";
import { defineConfig, type Connect } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import { fakeJwt, TEST_USER } from "../helpers/auth-seed.ts";
import type { Draft, EditJob, JobRef, Proposal, RevisionRequest, TemplateVersion } from "../../src/api/certificate-studio.ts";
import { sampleScene } from "../../src/pages/studio/sample.ts";
import type { Batch } from "../../src/api/certificate-studio.ts";
import { batchContract, emptyBatch, sampleCsv } from "./batch-contract.ts";

async function bytes(req: IncomingMessage) {
  const chunks: Buffer[] = [];
  for await (const chunk of req) chunks.push(Buffer.from(chunk));
  return Buffer.concat(chunks);
}

// Isolated loopback fixture. All state belongs to this one synthetic tenant and dies with the server.
function contract(): Connect.NextHandleFunction {
  const drafts = new Map<string, Draft>();
  const files = new Map<string, Buffer | null>();
  const uploadIntents = new Map<string, string>();
  const mimeTypes = new Map<string, string>();
  const fileOwners = new Map<string, { draftId: string; category: string; available: boolean }>();
  const versions = new Map<string, TemplateVersion & { scene: Draft["scene"] }>();
  const batches = new Map<string, Batch>();
  const fileNames = new Map<string, string>();
  const batchFixture = batchContract(batches, (id, batchId) => {
    const owner = fileOwners.get(id);
    return owner?.available && owner.draftId === batchId && owner.category === "certificate-csv" ? files.get(id) ?? null : null;
  }, (id) => versions.get(id)!.scene.fields, (buffer, type, name) => {
    const id = randomUUID();
    files.set(id, buffer); mimeTypes.set(id, type); fileNames.set(id, name);
    return id;
  });
  const writes = new Map<string, { raw: string; result: unknown }>();
  const jobs = new Map<string, { ref: JobRef; poll: number; result: EditJob["result"]; partial: boolean; draftId: string }>();
  const intents = new Map<string, { body: string; ref: JobRef }>();
  const created = new Map<string, Draft>();
  const assetLinks = new Map<string, { id: string; expires: number; inline: boolean }>();
  function blank(): Draft {
    return { draftId: randomUUID(), revision: 1, fromTemplateVersionId: null,
      scene: { schemaVersion: 1, page: { widthMm: 297, heightMm: 210, backgroundColor: "#ffffff" }, fields: [], elements: [] } };
  }
  const two = blank();
  const sample = sampleScene(two, randomUUID());
  const title = sample.elements[0];
  if (title.kind === "text") two.scene = { ...sample, elements: [
    title, { ...title, id: "subtitle", text: "Design workshop", boxMm: [25, 70, 247, 20] },
    { ...sample.elements[1], locked: true },
  ] };
  drafts.set(two.draftId, two);

  function decorate(draft: Draft, scene: Draft["scene"]) {
    const id = randomUUID();
    const { widthMm, heightMm } = scene.page;
    const frame = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${widthMm} ${heightMm}"><rect width="100%" height="100%" fill="#fffaf0"/><rect x="7" y="7" width="${widthMm - 14}" height="${heightMm - 14}" fill="none" stroke="#ad874e" stroke-width="1.5"/><rect x="10" y="10" width="${widthMm - 20}" height="${heightMm - 20}" fill="none" stroke="#ad874e" stroke-width=".4"/></svg>`;
    mimeTypes.set(id, "image/svg+xml");
    files.set(id, Buffer.from(frame));
    fileOwners.set(id, { draftId: draft.draftId, category: "certificate-background", available: true });
    scene.elements = scene.elements.filter((item) => item.kind !== "image" || item.role !== "background");
    scene.elements.unshift({ id: "background", kind: "image", role: "background", fit: "cover", locked: true, fileAssetId: id, boxMm: [0, 0, widthMm, heightMm] });
  }

  return async (req, res, next) => {
    const url = new URL(req.url ?? "/", "http://localhost");
    const route = url.pathname;
    const json = (body: unknown, status = 200) => {
      res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store" });
      res.end(JSON.stringify(body));
    };
    if (batchFixture.checkout(req, res, url)) return;
    if (route === "/studio-preview/roster.csv") {
      res.writeHead(200, { "Content-Type": "text/csv; charset=utf-8", "Content-Disposition": 'attachment; filename="workshop-roster.csv"' });
      res.end(sampleCsv());
      return;
    }
    if (route === "/studio-preview") {
      const token = fakeJwt({ sub: TEST_USER.sub, name: "Studio preview", tenant: TEST_USER.tenant, exp: Math.floor(Date.now() / 1000) + 86400 });
      let destination = url.searchParams.has("two") ? "/studio/" + two.draftId : "/studio";
      if (url.searchParams.has("batch") || url.searchParams.has("issuance")) {
        const id = randomUUID();
        versions.set(id, { templateId: randomUUID(), templateVersionId: id, name: "Workshop", versionNumber: 1, publishedAt: new Date().toISOString(), thumbnailFileId: null, scene: sample });
        const demo = emptyBatch(id, "Workshop roster");
        batches.set(demo.batchId, demo);
        destination = "/batches/" + demo.batchId + "/prepare";
        if (url.searchParams.has("issuance")) {
          batchFixture.seedReviewed(demo, url.searchParams.get("scenario") ?? "retry");
          destination = "/batches/" + demo.batchId + "/review";
        }
      }
      res.writeHead(200, { "Content-Type": "text/html", "Cache-Control": "no-store" });
      res.end(`<script>localStorage.setItem("fsh.dashboard.accessToken",${JSON.stringify(token)});localStorage.setItem("fsh.dashboard.tenant","acme");location.replace(${JSON.stringify(destination)});</script>`);
      return;
    }
    if (route === "/config.json") return json({ apiBase: "", defaultTenant: "acme", demoMode: false });
    if (route.startsWith("/signature-put/")) {
      const id = route.split("/").pop()!;
      if (req.method !== "PUT" || !files.has(id) || req.headers["content-type"] !== mimeTypes.get(id) || req.headers.authorization) return json({}, 403);
      files.set(id, await bytes(req));
      return json({});
    }
    if (route.startsWith("/signature-read/")) {
      const link = assetLinks.get(route);
      const image = link && files.get(link.id);
      if (!link || !image || link.expires <= Date.now()) return json({}, 403);
      res.writeHead(200, { "Content-Type": mimeTypes.get(link.id)!, "Cache-Control": "no-store",
        "Content-Disposition": (link.inline ? "inline" : "attachment") + '; filename="' + (fileNames.get(link.id) ?? "asset") + '"' });
      return res.end(image);
    }
    if (!route.startsWith("/api/")) return next();
    if (!req.headers.authorization || req.headers.tenant !== "acme") return json({}, 401);
    if (route.endsWith("/identity/permissions")) return json(["Permissions.Certificates.Drafts.View", "Permissions.Certificates.Drafts.Design"]);
    if (route.endsWith("/identity/profile")) return json({ id: TEST_USER.sub, firstName: "Studio", lastName: "Preview" });
    if (route.endsWith("/tenants/me/status")) return json({ id: "acme", isActive: true, expiryState: "Active" });
    if (route === "/api/v1/files/upload-url") {
      const input = JSON.parse((await bytes(req)).toString());
      const draftImage = drafts.has(input.ownerId) && input.ownerType === "CertificateDraft" && ["certificate-reference", "certificate-logo", "certificate-signature"].includes(input.category) && ["image/jpeg", "image/png"].includes(input.contentType);
      const batchCsv = batches.has(input.ownerId) && input.ownerType === "CertificateBatch" && input.category === "certificate-csv" && input.contentType === "text/csv";
      if (input.visibility !== "Private" || (!draftImage && !batchCsv)) return json({}, 422);
      const uploadKey = String(req.headers["idempotency-key"] ?? randomUUID());
      const fileAssetId = uploadIntents.get(uploadKey) ?? randomUUID();
      uploadIntents.set(uploadKey, fileAssetId);
      if (!files.has(fileAssetId)) files.set(fileAssetId, null);
      mimeTypes.set(fileAssetId, input.contentType);
      fileOwners.set(fileAssetId, { draftId: input.ownerId, category: input.category, available: false });
      return json({ fileAssetId, uploadUrl: "/signature-put/" + fileAssetId, requiredHeaders: { "Content-Type": input.contentType }, expiresAt: new Date(Date.now() + 60000) });
    }
    const metadata = fileOwners.get(route.replace("/api/v1/files/", ""));
    if (metadata) return json({ id: route.split("/").pop(), status: metadata.available ? "Available" : "PendingUpload", scanStatus: metadata.available ? 1 : 0 });
    const file = /^\/api\/v1\/files\/([^/]+)\/(url|finalize)$/.exec(route);
    if (file) {
      if (!files.get(file[1])?.length) return json({}, 404);
      if (file[2] === "finalize") {
        fileOwners.get(file[1])!.available = true;
        return json({ id: file[1], status: "Available", visibility: "Private", scanStatus: 1 });
      }
      const inline = url.searchParams.get("inline") === "true";
      if (!inline && !fileNames.has(file[1])) return json({}, 400);
      const expires = Date.now() + 60000;
      const path = "/signature-read/" + randomUUID();
      assetLinks.set(path, { id: file[1], expires, inline });
      return json({ url: path, expiresAt: new Date(expires) });
    }
    const key = String(req.headers["idempotency-key"] ?? "");
    const base = "/api/v1/certificates";
    const versionList = [...versions.values()].reverse();
    function page<T>(items: T[]) {
      const pageNumber = Number(url.searchParams.get("pageNumber") ?? 1);
      const pageSize = Number(url.searchParams.get("pageSize") ?? 20);
      return { items: items.slice((pageNumber - 1) * pageSize, pageNumber * pageSize), pageNumber, pageSize, totalCount: items.length, totalPages: Math.ceil(items.length / pageSize) };
    }
    if (route === base + "/templates") {
      const latest = versionList.filter((item, index) => versionList.findIndex((v) => v.templateId === item.templateId) === index);
      const matches = latest.filter((item) => item.name.toLowerCase().includes((url.searchParams.get("search") ?? "").toLowerCase()));
      return json(page(matches.map((v) => ({ templateId: v.templateId, name: v.name, latestVersionId: v.templateVersionId, versionNumber: v.versionNumber, thumbnailFileId: v.thumbnailFileId, updatedAt: v.publishedAt }))));
    }
    if (route.startsWith(base + "/templates/") && route.endsWith("/versions")) {
      return json(page(versionList.filter((v) => v.templateId === route.split("/").at(-2))));
    }
    if (route.startsWith(base + "/template-versions/")) {
      const version = versions.get(route.split("/").pop()!);
      return version ? json(version) : json({}, 404);
    }
    if (route.startsWith(base + "/") && await batchFixture.serve(req, res, url)) return;
    if ((route.endsWith("/publish") || route === base + "/batches") && req.method === "POST") {
      const raw = (await bytes(req)).toString();
      const input = JSON.parse(raw);
      if (!key) return json({}, 400);
      const previous = writes.get(key);
      if (previous) return raw === previous.raw ? json(previous.result, 201) : json({}, 409);
      if (route.endsWith("/batches")) {
        if (!versions.has(input.templateVersionId)) return json({}, 404);
        const batch = emptyBatch(input.templateVersionId, input.name);
        batches.set(batch.batchId, batch);
        writes.set(key, { raw, result: batch });
        return json(batch, 201);
      }
      const draft = drafts.get(route.split("/").at(-2)!);
      if (!draft) return json({}, 404);
      if (draft.revision !== input.expectedRevision) return json({ code: "REVISION_CONFLICT", currentRevision: draft.revision }, 409);
      const latest = versionList.find((v) => v.templateId === input.templateId);
      if (input.templateId && (!latest || latest.templateVersionId !== input.expectedLatestVersionId)) return json({ code: "TEMPLATE_VERSION_CONFLICT", detail: "The latest template version has changed." }, 409);
      const version: TemplateVersion = { templateId: input.templateId ?? randomUUID(), templateVersionId: randomUUID(),
        versionNumber: (latest?.versionNumber ?? 0) + 1, name: input.name, publishedAt: new Date().toISOString(), thumbnailFileId: null };
      versions.set(version.templateVersionId, { ...version, scene: structuredClone(draft.scene) });
      writes.set(key, { raw, result: version });
      return json(version, 201);
    }
    if (route === "/api/v1/certificates/drafts" && req.method === "POST") {
      const input = JSON.parse((await bytes(req)).toString());
      const version = versions.get(input.fromTemplateVersionId);
      if (!key || (input.fromTemplateVersionId && !version)) return json({}, 422);
      const draft = created.get(key) ?? blank();
      if (version && !created.has(key)) { draft.fromTemplateVersionId = version.templateVersionId; draft.scene = structuredClone(version.scene); }
      created.set(key, draft);
      if (!drafts.has(draft.draftId)) drafts.set(draft.draftId, draft);
      return json(draft, 201);
    }
    const match = /^\/api\/v1\/certificates\/drafts\/([^/]+)(\/ai-edits)?$/.exec(route);
    if (match) {
      const draft = drafts.get(match[1]);
      if (!draft) return json({}, 404);
      if (req.method === "GET") return json(draft);
      const raw = (await bytes(req)).toString();
      const input = JSON.parse(raw);
      const conflict = () => json({ code: "REVISION_CONFLICT", currentRevision: draft.revision, detail: "The draft revision has changed." }, 409);
      if (!match[2] && req.method === "PUT") {
        if (input.expectedRevision !== draft.revision) return conflict();
        if (input.candidateId) {
          const proposal = [...jobs.values()].find((item) => item.draftId === draft.draftId && item.result && "candidateId" in item.result && item.result.candidateId === input.candidateId)?.result as Proposal | undefined;
          if (proposal?.baseRevision !== draft.revision || JSON.stringify(proposal.scene) !== JSON.stringify(input.scene)) return json({}, 422);
        }
        const next = { ...draft, revision: draft.revision + 1, scene: input.scene };
        drafts.set(draft.draftId, next);
        return json(next);
      }
      if (req.method !== "POST" || !key) return json({}, 400);
      const previous = intents.get(key);
      if (previous) return previous.body === raw ? json(previous.ref, 202) : conflict();
      const request: RevisionRequest = input;
      if (request.baseRevision !== draft.revision) return conflict();
      const scene = structuredClone(draft.scene);
      const headings = scene.elements.filter((item) => item.kind === "text" && !item.locked);
      const target = request.targetElementIds.length ? headings.find((item) => item.id === request.targetElementIds[0]) : headings.length === 1 ? headings[0] : undefined;
      let result: EditJob["result"];
      if (request.referenceFileIds.some((id) => {
        const file = fileOwners.get(id);
        return !file?.available || file.draftId !== draft.draftId || file.category !== "certificate-reference";
      })) return json({}, 422);
      const backgroundOnly = request.mode === "revise" && request.backgroundOnly === true;
      if (backgroundOnly && scene.elements.some((item) => item.kind === "image" && item.role === "background" && item.locked)) return json({ detail: "Unlock the background first." }, 422);
      const partial = request.mode === "generate" && /plain fallback/i.test(request.prompt);
      if (backgroundOnly || request.mode === "generate") {
        if (request.mode === "generate") {
          const title = scene.elements.find((item) => item.kind === "text");
          if (title?.kind === "text") { title.text = "Certificate of Achievement"; title.style.color = "#75562e"; }
        }
        if (partial) {
          scene.page.backgroundColor = "#fffaf0";
          scene.elements = scene.elements.filter((item) => item.kind !== "image" || item.role !== "background");
        } else {
          decorate(draft, scene);
        }
        result = { candidateId: randomUUID(), baseRevision: draft.revision,
          changedElementIds: backgroundOnly ? ["background"] : scene.elements.map((item) => item.id), scene };
      } else if (!target || target.kind !== "text") {
        result = { outcome: "needsClarification", question: "Which heading would you like to change?", elementIds: headings.map((item) => item.id) };
      } else {
        target.style.color = "#B8860B";
        result = { candidateId: randomUUID(), baseRevision: draft.revision, changedElementIds: [target.id], scene };
      }
      const ref: JobRef = { jobId: randomUUID(), kind: "aiEdit", status: "queued", pollAfterMs: 400 };
      jobs.set(ref.jobId, { ref, poll: 0, result, partial, draftId: draft.draftId });
      intents.set(key, { body: raw, ref });
      return json(ref, 202);
    }
    const job = jobs.get(route.replace("/api/v1/certificates/jobs/", ""));
    if (job) {
      const done = ++job.poll >= 2;
      return json({ ...job.ref, status: done ? (job.partial ? "partiallySucceeded" : "succeeded") : "running", pollAfterMs: done ? 0 : 400, progress: { total: 1, completed: done ? 1 : 0 }, result: done ? job.result : null, error: done && job.partial ? { code: "BACKGROUND_UNAVAILABLE", message: "Background generation timed out.", retryable: true } : null });
    }
    return json({}, 404);
  };
}

export default defineConfig({
  cacheDir: "node_modules/.vite-studio-preview",
  plugins: [{ name: "studio-contract", configureServer(server) { server.middlewares.use(contract()); } }, react(), tailwindcss()],
  resolve: { alias: { "@": path.resolve(import.meta.dirname, "../../src") } },
  server: { host: "127.0.0.1", port: 5186, strictPort: true },
});
