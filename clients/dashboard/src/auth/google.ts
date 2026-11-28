import { apiFetch } from "@/lib/api-client";
import type { TokenResponse } from "@/auth/api";

const base = "/api/v1/identity/token/google";

export const googleConfig = () => apiFetch<{ clientId: string | null }>(base + "/config", {
  skipAuth: true, headers: { tenant: "root" },
});

function googlePost<T>(path: string, tenant: string, body: object, signal: AbortSignal) {
  return apiFetch<T>(base + path, {
    method: "POST", skipAuth: true, headers: { tenant, "X-FSH-App": "dashboard" }, body: JSON.stringify(body), signal,
  });
}

export const prepareGoogleWorkspace = (credential: string, signal: AbortSignal) =>
  googlePost<{ tenantId: string; status: string }>("/workspace", "root", { credential }, signal);

export const signInWithGoogle = (tenant: string, credential: string, signal: AbortSignal, twoFactorCode?: string) =>
  googlePost<TokenResponse>("/issue", tenant, { credential, twoFactorCode }, signal);
