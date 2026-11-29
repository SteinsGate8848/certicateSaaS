import { useRef, useState } from "react";
import { useMutation } from "@tanstack/react-query";
import { ApiRequestError } from "@/lib/api-client";

/** Keep an unanswered POST's identity across reloads. Include every request field in the intent. */
export function useStudioSubmit<T extends object>(scope: string) {
  const running = useRef(false);
  type Operation = (input: T, key: string) => Promise<void>;
  const { mutateAsync, isPending } = useMutation({
    mutationFn: ({ input, key, operation }: { input: T; key: string; operation: Operation }) => operation(input, key),
    networkMode: "always", retry: false,
  });
  const [error, setError] = useState("");
  async function submit(input: T, operation: Operation) {
    if (running.current) return;
    running.current = true;
    setError("");
    const slot = scope + ".submit." + JSON.stringify(input);
    try {
      const key = sessionStorage.getItem(slot) ?? crypto.randomUUID();
      sessionStorage.setItem(slot, key);
      await mutateAsync({ input, key, operation });
      sessionStorage.removeItem(slot);
    } catch (cause) {
      // A transport failure is ambiguous. Replaying the same key recovers the original result.
      if (cause instanceof ApiRequestError && cause.status >= 400 && cause.status < 500 && cause.status !== 408) {
        sessionStorage.removeItem(slot);
      }
      setError(cause instanceof Error ? cause.message : String(cause));
    } finally {
      running.current = false;
    }
  }
  return { pending: isPending, error, submit, clearError: () => setError("") };
}
