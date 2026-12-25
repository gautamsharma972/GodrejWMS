import * as SecureStore from "expo-secure-store";
import { useCallback, useEffect, useState } from "react";
import { ApiError } from "../api/client";
import { getAssistantProvider } from "../api/endpoints";

/** Permission to send chat data to an outside AI company (App Store guideline 5.1.2(i)). Asked once per person on this phone, for a named
 * company: if the server later switches to another company, the earlier answer does not count and the person is asked again. When the AI runs on
 * our own server nothing leaves it, so nobody is asked. */

/** A server from before /assistant/provider existed cannot say which AI it uses, so assume the outside one and ask. */
const ASSUMED_COMPANY = "Anthropic";

const keyFor = (userId: string) => `godrejwms.aiConsent.${userId.replace(/[^A-Za-z0-9._-]/g, "_")}`;

async function readConsent(userId: string): Promise<string | null> {
  try {
    return await SecureStore.getItemAsync(keyFor(userId));
  } catch {
    return null; // unreadable counts as "not given": ask again rather than send without permission
  }
}

export type AiConsentStatus = "checking" | "ask" | "allowed" | "unreachable";

export function useAiConsent(token: string | null, userId: string | undefined, enabled = true) {
  const [status, setStatus] = useState<AiConsentStatus>("checking");
  /** The outside company, or null when the AI runs on our own server. */
  const [company, setCompany] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!enabled || !token || !userId) return;
    let live = true;
    (async () => {
      const given = await readConsent(userId);
      try {
        const provider = await getAssistantProvider(token).catch((e) => {
          if (e instanceof ApiError && e.status === 404) return { company: ASSUMED_COMPANY };
          throw e;
        });
        if (!live) return;
        setCompany(provider.company);
        setStatus(provider.company === null || provider.company === given ? "allowed" : "ask");
      } catch {
        // Without an answer from the server we do not know where the data would go, so nothing is sent.
        if (live) setStatus("unreachable");
      }
    })();
    return () => {
      live = false;
    };
  }, [enabled, token, userId, attempt]);

  const retry = useCallback(() => {
    setStatus("checking");
    setAttempt((n) => n + 1);
  }, []);

  /** Looks again without going back to "checking", so a screen that is already showing does not jump. */
  const refresh = useCallback(() => setAttempt((n) => n + 1), []);

  const allow = useCallback(async () => {
    if (!userId || !company) return;
    await SecureStore.setItemAsync(keyFor(userId), company).catch(() => undefined); // not saved: allowed now, asked again next time
    setStatus("allowed");
  }, [userId, company]);

  const withdraw = useCallback(async () => {
    if (!userId) return;
    await SecureStore.deleteItemAsync(keyFor(userId));
    setStatus("ask");
  }, [userId]);

  return { status, company, retry, refresh, allow, withdraw };
}
