import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { isTwoFactorRequiredError } from "@/auth/api";
import { googleConfig, prepareGoogleWorkspace, signInWithGoogle } from "@/auth/google";
import { useAuth } from "@/auth/use-auth";
import { GoogleSignInButton } from "./google-sign-in-button";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

export function GoogleWorkspaceLogin({ onSignedIn }: { onSignedIn: () => void }) {
  const { t } = useTranslation("auth");
  const { completeLogin } = useAuth();
  const config = useQuery({ queryKey: ["google-sign-in-config"], queryFn: googleConfig, staleTime: 300_000, retry: false });
  const active = useRef<AbortController | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [challenge, setChallenge] = useState<{ tenant: string; credential: string } | null>(null);
  const [code, setCode] = useState("");
  useEffect(() => () => active.current?.abort(), []);

  async function enter(credential: string, tenant?: string, twoFactorCode?: string) {
    active.current?.abort();
    const controller = new AbortController();
    active.current = controller;
    const { signal } = controller;
    setBusy(true);
    setError("");
    try {
      if (!tenant) {
        let delay = 2500;
        for (;;) {
          signal.throwIfAborted();
          const workspace = await prepareGoogleWorkspace(credential, signal);
          if (workspace.status === "Completed") {
            tenant = workspace.tenantId;
            break;
          }
          if (workspace.status === "Failed") throw new Error(t("google.provisionFailed"));
          await new Promise(resolve => window.setTimeout(resolve, delay));
          delay = Math.min(delay * 2, 15000);
        }
      }
      const tokens = await signInWithGoogle(tenant, credential, signal, twoFactorCode);
      if (!signal.aborted) {
        completeLogin(tenant, tokens);
        onSignedIn();
      }
    } catch (err) {
      if (signal.aborted) return;
      if (tenant && isTwoFactorRequiredError(err)) {
        setChallenge({ tenant, credential });
        setCode("");
      } else {
        setError(err instanceof Error ? err.message : t("google.failed"));
      }
    } finally {
      if (!signal.aborted) setBusy(false);
    }
  }

  if (!config.isPending && !config.data?.clientId) return null;
  return (
    <section className="mt-5 space-y-3 border-t pt-4" aria-label={t("google.title")}>
      {busy ? <p role="status" className="text-sm">{t("google.provisioning")}</p> : challenge ? (
        <form className="space-y-2" onSubmit={event => {
          event.preventDefault();
          void enter(challenge.credential, challenge.tenant, code);
        }}>
          <Label htmlFor="google-code">{t("twoFactor.title")}</Label>
          <Input id="google-code" required autoComplete="one-time-code" inputMode="numeric" pattern="[0-9]{6}"
            value={code} onChange={event => setCode(event.target.value)} />
          <Button type="submit">{t("google.continue")}</Button>
        </form>
      ) : (
        <GoogleSignInButton clientId={config.data?.clientId} onCredential={credential => void enter(credential)}
          onError={() => setError(t("google.failed"))} />
      )}
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    </section>
  );
}
