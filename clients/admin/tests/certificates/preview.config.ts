import { randomUUID } from "node:crypto";
import { resolve } from "node:path";
import type { IncomingMessage } from "node:http";
import { defineConfig, type Connect } from "vite";
import react from "@vitejs/plugin-react";
import tailwind from "@tailwindcss/vite";
import { CertificateOperationsPermissions as permissions } from "../../src/lib/permissions.ts";
import type { OperationsJob } from "../../src/api/certificate-jobs.ts";
import { fakeJwt } from "../helpers/auth-seed.ts";

function fixture(): Connect.NextHandleFunction {
  function createSession(role: string) {
    const tenant = role.startsWith("tenant") ? "acme" : "root";
    const grants = role === "operator" || role === "tenant-with-grant" ? [permissions.View, permissions.Retry] : role === "viewer" ? [permissions.View] : [];
    const user = randomUUID();
    const token = fakeJwt({ sub: user, name: "Preview operator", tenant, exp: Math.floor(Date.now() / 1000) + 3600 });
    const orderId = randomUUID();
    const job: OperationsJob = { jobId: randomUUID(), kind: "export", currency: "USD", quotedAmountMinor: 920, settledAmountMinor: null, adjustmentAmountMinor: null, orderId, tenantId: "acme", status: "partiallySucceeded",
      succeeded: 90, failed: 2, orderStatus: "authorized", errorCode: "STORAGE_TIMEOUT", retryable: true };
    const closed: OperationsJob = { ...job, jobId: randomUUID(), succeeded: 89, failed: 3, errorCode: "INVALID_DATA", retryable: false };
    return { tenant, grants, token, user, job, orderId, items: [job, closed],
      retries: new Map<string, { source: string; actor: string; reason: string; jobId: string }>(), polls: 0 };
  }
  const sessions = new Map<string, ReturnType<typeof createSession>>();
  const base = "/api/v1/ops/certificates/jobs";
  async function body(req: IncomingMessage) {
    const chunks: Buffer[] = [];
    for await (const part of req) chunks.push(Buffer.from(part));
    return JSON.parse(Buffer.concat(chunks).toString() || "{}");
  }
  return async (req, res, next) => {
    const url = new URL(req.url ?? "/", "http://127.0.0.1");
    const path = url.pathname;
    function json(status: number, data: unknown) {
      res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store" });
      res.end(JSON.stringify(data));
    }
    if (path === "/ops-preview") {
      const session = createSession(url.searchParams.get("role") ?? "operator");
      sessions.set(session.token, session);
      const values = { accessToken: session.token, tenant: session.tenant, permissions: JSON.stringify(session.grants) };
      const destination = "/operations/certificates?orderId=" + session.orderId;
      res.writeHead(200, { "Content-Type": "text/html", "Cache-Control": "no-store" });
      res.end(`<script>for(const [k,v] of Object.entries(${JSON.stringify(values)}))localStorage.setItem("fsh.admin."+k,v);location.replace(${JSON.stringify(destination)})</script>`);
      return;
    }
    if (!path.startsWith("/api/")) return next();
    const session = sessions.get(req.headers.authorization?.replace(/^Bearer /, "") ?? "");
    if (!session) return json(401, {});
    if (path.endsWith("/identity/permissions")) return json(200, session.grants);
    if (path.endsWith("/identity/profile")) return json(200, { id: session.user, firstName: "Preview", lastName: "Operator" });
    if (path.endsWith("unread-count")) return json(200, 0);
    if (path.includes("/notifications")) return json(200, []);
    if (!path.startsWith(base)) return json(404, {});
    if (session.tenant !== "root" || !session.grants.includes(permissions.View)) return json(403, {});
    if (path === base && req.method === "GET") {
      const jobId = url.searchParams.get("jobId"), orderId = url.searchParams.get("orderId");
      if (!!jobId === !!orderId) return json(400, {});
      const items = session.items.filter((j) => jobId ? j.jobId === jobId : j.orderId === orderId);
      for (const item of items) {
        if (item.status === "running" && ++session.polls > 1) {
          Object.assign(item, { status: "succeeded", succeeded: 92, failed: 0 });
          for (const attempt of session.items) {
            Object.assign(attempt, { orderStatus: "settled", settledAmountMinor: 920, adjustmentAmountMinor: 0 });
          }
        }
      }
      return json(200, { items });
    }
    if (req.method !== "POST" || !path.endsWith("/retry")) return json(404, {});
    if (!session.grants.includes(permissions.Retry)) return json(403, {});
    const source = path.split("/").at(-2)!;
    const { reason } = await body(req);
    if (typeof reason !== "string" || !reason.trim() || reason.length > 500) return json(422, {});
    const key = String(req.headers["idempotency-key"] ?? "");
    if (!key) return json(400, {});
    let receipt = session.retries.get(key);
    if (receipt && (receipt.source !== source || receipt.reason !== reason)) return json(409, {});
    if (!receipt) {
      if (source !== session.job.jobId || !session.job.retryable) return json(409, { detail: "The task is no longer retryable." });
      receipt = { source, actor: session.user, reason, jobId: randomUUID() };
      session.retries.set(key, receipt);
      session.job.retryable = false;
      session.items.push({ ...session.job, jobId: receipt.jobId, errorCode: null, succeeded: null, failed: null, status: "running" });
    }
    return json(202, { jobId: receipt.jobId, kind: "export", status: "queued", pollAfterMs: 500 });
  };
}
export default defineConfig({
  cacheDir: "node_modules/.vite-certificate-operations",
  plugins: [{ name: "certificate-operations-preview", configureServer(server) { server.middlewares.use(fixture()); } }, react(), tailwind()],
  resolve: { alias: { "@": resolve(import.meta.dirname, "../../src") } },
  server: { host: "127.0.0.1", port: 5187, strictPort: true },
});
