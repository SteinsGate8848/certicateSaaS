import { useEffect, useEffectEvent, useRef } from "react";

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
  clientId: string;
  onCredential: (credential: string) => void;
  onError: () => void;
}) {
  const container = useRef<HTMLDivElement>(null);
  const receive = useEffectEvent(onCredential);
  const fail = useEffectEvent(onError);

  useEffect(() => {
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
    <div ref={container} className="google-sign-in-button min-h-8 w-full min-w-0"
      onLoadCapture={markFrameSettled} onErrorCapture={markFrameSettled} />
  );
}
