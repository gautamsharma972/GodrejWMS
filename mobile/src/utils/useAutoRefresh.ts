import { useFocusEffect } from "expo-router";
import { useCallback, useRef, useState } from "react";

const REFRESH_MS = 10_000;

/** Reads `fetcher` when the screen gains focus and then every 10 seconds while it stays focused.
 * A failed read keeps the data already shown and reports it in `error`. */
export function useAutoRefresh<T>(fetcher: (() => Promise<T>) | null) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const busy = useRef(false);

  const load = useCallback(async () => {
    if (!fetcher || busy.current) return;
    busy.current = true;
    try {
      setData(await fetcher());
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Unable to load the consolidated pick-list.");
    } finally {
      busy.current = false;
    }
  }, [fetcher]);

  useFocusEffect(
    useCallback(() => {
      void load();
      const timer = setInterval(() => void load(), REFRESH_MS);
      return () => clearInterval(timer);
    }, [load]),
  );

  /** Pull to refresh. */
  const refresh = useCallback(async () => {
    setIsRefreshing(true);
    await load();
    setIsRefreshing(false);
  }, [load]);

  return { data, error, isRefreshing, refresh };
}
