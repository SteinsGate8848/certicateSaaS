/// <reference types="vite/client" />
import path from "node:path";
import { randomUUID } from "node:crypto";
import type { IncomingMessage } from "node:http";
import { defineConfig, type Connect } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import { fakeJwt, TEST_USER } from "../helpers/auth-seed.ts";
import type { Draft, EditJob, JobRef, Proposal, RevisionRequest } from "../../src/api/certificate-studio.ts";
import { sampleScene } from "../../src/pages/studio/sample.ts";

async function bytes(req: IncomingMessage) {
  const chunks: Buffer[] = [];
  for await (const chunk of req) chunks.push(Buffer.from(chunk));
  return Buffer.concat(chunks);
}

// Isolated loopback fixture. All state belongs to this one synthetic tenant and dies with the server.
function contract(): Connect.NextHandleFunction {
  const drafts = new Map<string, Draft>();
  const files = new Map<string, Buffer | null>();
  const jobs = new Map<string, { ref: JobRef; poll: number; result: EditJob["result"]; draftId: string }>();
  const intents = new Map<string, { body: string; ref: JobRef }>();
  const created = new Map<string, Draft>();
  const assetLinks = new Map<string, { id: string; expires: number }>();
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

  return async (req, res, next) => {
    const url = new URL(req.url ?? "/", "http://localhost");
    const route = url.pathname;
    const json = (body: unknown, status = 200) => {
      res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store" });
      res.end(JSON.stringify(body));
    };
    if (route === "/studio-preview") {
      const token = fakeJwt({ sub: TEST_USER.sub, name: "Studio preview", tenant: TEST_USER.tenant, exp: Math.floor(Date.now() / 1000) + 86400 });
      const destination = url.searchParams.has("two") ? "/studio/" + two.draftId : "/studio";
      res.writeHead(200, { "Content-Type": "text/html", "Cache-Control": "no-store" });
      res.end(`<script>localStorage.setItem("fsh.dashboard.accessToken",${JSON.stringify(token)});localStorage.setItem("fsh.dashboard.tenant","acme");location.replace(${JSON.stringify(destination)});</script>`);
      return;
    }
    if (route === "/config.json") return json({ apiBase: "", defaultTenant: "acme", demoMode: false });
    if (route.startsWith("/signature-put/")) {
      const id = route.split("/").pop()!;
      if (req.method !== "PUT" || !files.has(id) || req.headers["content-type"] !== "image/png" || req.headers.authorization) return json({}, 403);
      files.set(id, await bytes(req));
      return json({});
    }
    if (route.startsWith("/signature-read/")) {
      const link = assetLinks.get(route);
      const image = link && files.get(link.id);
      if (!link || !image || link.expires <= Date.now()) return json({}, 403);
      res.writeHead(200, { "Content-Type": "image/png", "Cache-Control": "no-store" });
      return res.end(image);
    }
    if (!route.startsWith("/api/")) return next();
    if (!req.headers.authorization || req.headers.tenant !== "acme") return json({}, 401);
    if (route.endsWith("/identity/permissions")) return json(["Permissions.Certificates.Drafts.View", "Permissions.Certificates.Drafts.Design"]);
    if (route.endsWith("/identity/profile")) return json({ id: TEST_USER.sub, firstName: "Studio", lastName: "Preview" });
    if (route.endsWith("/tenants/me/status")) return json({ id: "acme", isActive: true, expiryState: "Active" });
    if (route === "/api/v1/files/upload-url") {
      const input = JSON.parse((await bytes(req)).toString());
      if (!drafts.has(input.ownerId) || input.ownerType !== "CertificateDraft" || input.visibility !== "Private" || input.category !== "certificate-signature") return json({}, 422);
      const fileAssetId = randomUUID();
      files.set(fileAssetId, null);
      return json({ fileAssetId, uploadUrl: "/signature-put/" + fileAssetId, requiredHeaders: { "Content-Type": "image/png" }, expiresAt: new Date(Date.now() + 60000) });
    }
    const file = /^\/api\/v1\/files\/([^/]+)\/(url|finalize)$/.exec(route);
    if (file) {
      if (!files.get(file[1])?.length) return json({}, 404);
      if (file[2] === "finalize") return json({ id: file[1], status: "Available", visibility: "Private", scanStatus: 1 });
      if (url.searchParams.get("inline") !== "true") return json({}, 400);
      const expires = Date.now() + 60000;
      const path = "/signature-read/" + randomUUID();
      assetLinks.set(path, { id: file[1], expires });
      return json({ url: path, expiresAt: new Date(expires) });
    }
    const key = String(req.headers["idempotency-key"] ?? "");
    if (route === "/api/v1/certificates/drafts" && req.method === "POST") {
      const draft = created.get(key) ?? blank();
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
      if (!target || target.kind !== "text") {
        result = { outcome: "needsClarification", question: "Which heading would you like to change?", elementIds: headings.map((item) => item.id) };
      } else {
        target.style.color = "#B8860B";
        result = { candidateId: randomUUID(), baseRevision: draft.revision, changedElementIds: [target.id], scene };
      }
      const ref: JobRef = { jobId: randomUUID(), kind: "aiEdit", status: "queued", pollAfterMs: 400 };
      jobs.set(ref.jobId, { ref, poll: 0, result, draftId: draft.draftId });
      intents.set(key, { body: raw, ref });
      return json(ref, 202);
    }
    const job = jobs.get(route.replace("/api/v1/certificates/jobs/", ""));
    if (job) {
      const done = ++job.poll >= 2;
      return json({ ...job.ref, status: done ? "succeeded" : "running", pollAfterMs: done ? 0 : 400, progress: { total: 1, completed: done ? 1 : 0 }, result: done ? job.result : null, error: null });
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
