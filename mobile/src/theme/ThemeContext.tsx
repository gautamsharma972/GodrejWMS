import * as SecureStore from "expo-secure-store";
import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { Appearance, View } from "react-native";
import { applyScheme, colors, type Scheme } from "./index";

/** What the person chose: a fixed theme, or "system" to follow the phone's light/dark setting. */
export type ThemeMode = "light" | "dark" | "system";

const KEY = "themeMode";

interface ThemeValue {
  mode: ThemeMode;
  scheme: Scheme;
  /** Bumps on every real change of colours; used as a React key so the whole tree draws again with the new palette. */
  version: number;
  setMode: (mode: ThemeMode) => void;
}

const ThemeContext = createContext<ThemeValue>({ mode: "light", scheme: "light", version: 0, setMode: () => undefined });

const resolve = (mode: ThemeMode): Scheme => (mode === "system" ? (Appearance.getColorScheme() === "dark" ? "dark" : "light") : mode);

/** Holds the theme choice (saved on the device), applies the matching palette and re-renders the app when it changes. Nothing is drawn until the
 * saved choice has been read, so a dark-theme user never sees a flash of light. */
export function ThemeProvider({ children }: { children: ReactNode }) {
  const [mode, setModeState] = useState<ThemeMode>("light");
  const [scheme, setScheme] = useState<Scheme>("light");
  const [version, setVersion] = useState(0);
  const [ready, setReady] = useState(false);

  const apply = useCallback((next: ThemeMode) => {
    const resolved = resolve(next);
    // Keep the system's own pieces (alerts, keyboard, share sheet) in step with the app's choice; "unspecified" hands the decision back to the phone.
    Appearance.setColorScheme(next === "system" ? "unspecified" : next);
    if (applyScheme(resolved)) setVersion((v) => v + 1);
    setScheme(resolved);
  }, []);

  useEffect(() => {
    let alive = true;
    SecureStore.getItemAsync(KEY)
      .then((saved) => {
        if (!alive) return;
        const next: ThemeMode = saved === "dark" || saved === "system" ? saved : "light";
        setModeState(next);
        apply(next);
      })
      .catch(() => undefined)
      .finally(() => alive && setReady(true));
    return () => { alive = false; };
  }, [apply]);

  // Follow the phone's setting while the choice is "system".
  useEffect(() => {
    if (mode !== "system") return;
    const sub = Appearance.addChangeListener(() => apply("system"));
    return () => sub.remove();
  }, [mode, apply]);

  const setMode = useCallback((next: ThemeMode) => {
    setModeState(next);
    apply(next);
    SecureStore.setItemAsync(KEY, next).catch(() => undefined);
  }, [apply]);

  const value = useMemo(() => ({ mode, scheme, version, setMode }), [mode, scheme, version, setMode]);
  if (!ready) return <View style={{ flex: 1, backgroundColor: colors.background }} />;
  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>;
}

export const useTheme = () => useContext(ThemeContext);
