import { apiFetch } from "@/lib/api-client";

export type SseTokenResponse = { token: string };

/** Returns the single-use stream token and cancels the request if its subscribing page unmounts. */
export function issueSseToken(signal?: AbortSignal) {
  return apiFetch<SseTokenResponse>("/api/v1/sse/token", { method: "POST", signal });
}
