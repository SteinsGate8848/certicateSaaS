import { useEffect, useEffectEvent, useRef } from "react";
import { useTranslation } from "react-i18next";

let loading: Promise<void> | undefined;

function loadGoogleIdentityServices(): Promise<void> {
  if (typeof google !== "undefined" && google.accounts?.id) return Promise.resolve();
  if (!loading) {
    loading = new Promise<void>((resolve, reject) => {
      const script = document.createElement("script");
      script.src = "https://accounts.google.com/gsi/client?hl=en";
      script.async = true;
      script.onload = () => resolve();
      script.onerror = () => {
        script.remove();
        loading = undefined;
        reject(new Error("Google Identity Services unavailable"));
      };
      document.head.appendChild(script);
    });
  }
  return loading;
}

export function GoogleSignInButton({ clientId, onCredential, onError }: {
  clientId?: string | null;
  onCredential: (credential: string) => void;
  onError: () => void;
}) {
  const { t } = useTranslation("auth");
  const container = useRef<HTMLDivElement>(null);
  const receive = useEffectEvent(onCredential);
  const fail = useEffectEvent(onError);

  useEffect(() => {
    if (!clientId) return;
    let active = true;
    let observer: ResizeObserver | undefined;
    const target = container.current;
    void loadGoogleIdentityServices().then(() => {
      if (!active || !target) return;
      google.accounts.id.initialize({
        client_id: clientId,
        ux_mode: "popup",
        callback: result => {
          if (active && result.credential) receive(result.credential);
        },
      });
      let renderedWidth = 0;
      observer = new ResizeObserver(([entry]) => {
        const width = Math.min(400, Math.floor(entry.contentRect.width));
        if (!active || width <= 0 || width === renderedWidth) return;
        renderedWidth = width;
        delete target.dataset.frameSettled;
        target.replaceChildren();
        // Google's medium button always shows the generic sign-in label.
        google.accounts.id.renderButton(target, {
          type: "standard", theme: "outline", size: "medium", shape: "rectangular", width,
          locale: "en", text: "signin_with",
        });
      });
      observer.observe(target);
    }).catch(() => { if (active) fail(); });
    return () => {
      active = false;
      observer?.disconnect();
      target?.replaceChildren();
    };
  }, [clientId]);

  function markFrameSettled(event: React.SyntheticEvent<HTMLDivElement>) {
    if (event.target instanceof HTMLIFrameElement) event.currentTarget.dataset.frameSettled = "";
  }

  return (
    <div className="relative h-8 w-full max-w-[400px]">
      <div ref={container} className="google-sign-in-button relative z-1 w-full"
        onLoadCapture={markFrameSettled} onErrorCapture={markFrameSettled} />
      <button type="button" disabled aria-busy="true" className="google-sign-in-preview">
        <svg aria-hidden="true" width="14" height="14" viewBox="0 0 48 48">
          <path fill="#EA4335" d="M24 9.5c3.54 0 6.71 1.22 9.21 3.6l6.85-6.85C35.9 2.38 30.47 0 24 0 14.62 0 6.51 5.38 2.56 13.22l7.98 6.19C12.43 13.72 17.74 9.5 24 9.5z" />
          <path fill="#4285F4" d="M46.98 24.55c0-1.57-.15-3.09-.38-4.55H24v9.02h12.94c-.58 2.96-2.26 5.48-4.78 7.18l7.73 6c4.51-4.18 7.09-10.36 7.09-17.65z" />
          <path fill="#FBBC05" d="M10.53 28.59c-.48-1.45-.76-2.99-.76-4.59s.27-3.14.76-4.59l-7.98-6.19C.92 16.46 0 20.12 0 24c0 3.88.92 7.54 2.56 10.78l7.97-6.19z" />
          <path fill="#34A853" d="M24 48c6.48 0 11.93-2.13 15.89-5.81l-7.73-6c-2.15 1.45-4.92 2.3-8.16 2.3-6.26 0-11.57-4.22-13.47-9.91l-7.98 6.19C6.51 42.62 14.62 48 24 48z" />
        </svg>
        <span className="flex-1">{t("google.signIn", { lng: "en-US" })}</span>
      </button>
    </div>
  );
}
