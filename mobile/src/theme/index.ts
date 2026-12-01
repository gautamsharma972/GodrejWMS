import { StyleSheet } from "react-native";

// Shared design tokens for the Pickers app. Every screen/component should pull its colors,
// spacing, radii and type sizes from here instead of hard-coding its own StyleSheet values, so the
// whole app reads as one consistent, modern system rather than a pile of ad hoc screens.

const light = {
  // Brand
  primary: "#4f46e5",
  /** Indigo as text or a link on a surface; the fill colour above cannot also be readable text in the dark theme. */
  primaryLink: "#4f46e5",
  primaryDark: "#4338ca",
  primarySoft: "#eef2ff",
  primaryText: "#3730a3",
  accent2: "#06b6d4",
  accent2Soft: "#cffafe",

  // Ops-console chrome (dark header / tab bar) - a fixed design element, not a theme switch.
  ink: "#0b1120",
  inkElevated: "#121b2e",
  inkBorder: "#1f2a40",

  // Surfaces
  background: "#f4f6fb",
  surface: "#ffffff",
  surfaceAlt: "#eef1f8",
  border: "#e2e6f0",
  borderStrong: "#d1d5db",
  overlay: "rgba(15, 23, 42, 0.45)",

  // Text
  textPrimary: "#0f172a",
  textSecondary: "#475569",
  textMuted: "#64748b", // 4.8:1 on white (was #94a3b8, 2.6:1) - it carries real information such as hints and field labels
  textOnPrimary: "#ffffff",
  textOnDarkPrimary: "#f8fafc",
  textOnDarkSecondary: "#cbd5e1",
  textOnDarkMuted: "#94a3b8",

  // Semantic - soft tints (subtle contexts) ...
  success: "#16a34a",
  successSoft: "#dcfce7",
  successText: "#166534",
  warning: "#d97706",
  warningSoft: "#fef3c7",
  warningText: "#92400e",
  danger: "#dc2626",
  dangerSoft: "#fee2e2",
  dangerText: "#991b1b",
  info: "#0284c7",
  infoSoft: "#e0f2fe",
  infoText: "#075985",
  neutralSoft: "#f1f5f9",
  neutralText: "#475569",

  // ... and bold/filled versions, white text on top - the new default for status chips.
  successSolid: "#047857", // white text on the solid tones must reach 4.5:1 (AA)
  warningSolid: "#b45309",
  dangerSolid: "#dc2626",
  infoSolid: "#0369a1",
  neutralSolid: "#64748b",
  onSolid: "#ffffff",

  // Borders and fills that used to be hard-coded hex values scattered through the screens.
  primaryBorder: "#c7d2fe",
  successBorder: "#bbf7d0",
  dangerBorder: "#fecaca",
  divider: "#dbe2f3",
  track: "#dbe2f3",
  glass: "rgba(255, 255, 255, 0.72)",
  successTint: "#fbfffc",
  fillSoft: "#dfe8ff",
  fillSoftOn: "#c7d7ff",
  neutralBar: "#e2e8f0",
  neutralBarText: "#475569",
  authBg1: "#f8fbff",
  authBg2: "#eef4ff",
  authBg3: "#f7fbff",
  authGlowA: "rgba(79, 70, 229, 0.08)",
  authGlowB: "rgba(6, 182, 212, 0.06)",
};


export type Palette = { [K in keyof typeof light]: string };

const dark: Palette = {
  primary: "#5a5de8", // white text on it: 5.0:1
  primaryLink: "#818cf8", // on the dark surface: 5.8:1
  primaryDark: "#4f46e5",
  primarySoft: "#1d2347",
  primaryText: "#c7d2fe",
  accent2: "#22d3ee",
  accent2Soft: "#0c3040",

  ink: "#070b16",
  inkElevated: "#0f1626",
  inkBorder: "#1b2640",

  background: "#0b1020",
  surface: "#131a2c",
  surfaceAlt: "#1a2338",
  border: "#243049",
  borderStrong: "#34415c",
  overlay: "rgba(0, 0, 0, 0.6)",

  textPrimary: "#e8edf7",
  textSecondary: "#aeb8cc",
  textMuted: "#8a96b0", // 5.9:1 on the dark surface
  textOnPrimary: "#ffffff",
  textOnDarkPrimary: "#f8fafc",
  textOnDarkSecondary: "#cbd5e1",
  textOnDarkMuted: "#94a3b8",

  success: "#22c55e",
  successSoft: "#0f2c20",
  successText: "#86efac",
  warning: "#f59e0b",
  warningSoft: "#33280d",
  warningText: "#fcd34d",
  danger: "#dc2626", // white text on it: 4.8:1
  dangerSoft: "#381416",
  dangerText: "#fca5a5",
  info: "#38bdf8",
  infoSoft: "#0c2a3d",
  infoText: "#7dd3fc",
  neutralSoft: "#1c2438",
  neutralText: "#aeb8cc",

  successSolid: "#059669",
  warningSolid: "#b45309",
  dangerSolid: "#dc2626",
  infoSolid: "#0369a1",
  neutralSolid: "#64748b",
  onSolid: "#ffffff",

  primaryBorder: "#2f3a73",
  successBorder: "#1d5a3d",
  dangerBorder: "#6b2226",
  divider: "#243049",
  track: "#26314a",
  glass: "rgba(255, 255, 255, 0.06)",
  successTint: "#10261c",
  fillSoft: "#1d2b57",
  fillSoftOn: "#27397a",
  neutralBar: "#2a354d",
  neutralBarText: "#c3ccdd",
  authBg1: "#0b1020",
  authBg2: "#10172b",
  authBg3: "#0b1020",
  authGlowA: "rgba(99, 102, 241, 0.16)",
  authGlowB: "rgba(34, 211, 238, 0.08)",
};


export type Scheme = "light" | "dark";
let currentScheme: Scheme = "light";
let version = 0;

/** The colours every screen reads. The object is the same one for the life of the app; switching the theme rewrites it in place, and the styles
 * made with `themed` / `lazyTheme` below are rebuilt on their next use, so nothing keeps a stale colour. */
export const colors: Palette = { ...light };

/** Switches the palette. Returns true when it changed (so the caller knows to re-render). */
export function applyScheme(scheme: Scheme): boolean {
  if (scheme === currentScheme && version > 0) return false;
  Object.assign(colors, scheme === "dark" ? dark : light);
  currentScheme = scheme;
  version += 1;
  return true;
}

export const getScheme = (): Scheme => currentScheme;
export const statusBarStyle = (): "light" | "dark" => (currentScheme === "dark" ? "light" : "dark");

/** `StyleSheet.create`, but built on first use after every theme change, so the colours it reads are always the current theme's. */
export function themed<T extends StyleSheet.NamedStyles<T> | StyleSheet.NamedStyles<any>>(factory: () => T | StyleSheet.NamedStyles<T>): T {
  let cache: { version: number; styles: T } | null = null;
  return new Proxy({} as T, {
    get: (_target, key) => {
      if (!cache || cache.version !== version) cache = { version, styles: StyleSheet.create(factory()) as T };
      return (cache.styles as Record<string | symbol, unknown>)[key];
    },
  });
}

/** The same idea for a plain object of colours (tone tables and the like) that is read at module level. */
export function lazyTheme<T extends object>(factory: () => T): T {
  let cache: { version: number; value: T } | null = null;
  return new Proxy({} as T, {
    get: (_target, key) => {
      if (!cache || cache.version !== version) cache = { version, value: factory() };
      return (cache.value as Record<string | symbol, unknown>)[key];
    },
  });
}

/** A hand-picked soft tint for an accent colour (tile backgrounds); in the dark theme a deep tint instead of a pastel. */
const DARK_TINTS: Record<string, string> = {
  "#ccfbf1": "#0f2f2c", "#f3e8ff": "#2a1a47", "#dbeafe": "#12274a", "#ede9fe": "#251c4a", "#cffafe": "#0c2f38",
  "#eff6ff": "#0e2540", "#ecfdf5": "#0f2c20", "#fffbeb": "#33280d", "#fff1f2": "#381416",
  "#bfdbfe": "#1d3d6b", "#bbf7d0": "#1d5a3d", "#fde68a": "#5a4310", "#fecdd3": "#6b2226",
};
const DARK_ACCENTS: Record<string, string> = {
  "#0d9488": "#2dd4bf", "#7c3aed": "#a78bfa", "#1d4ed8": "#60a5fa", "#6d28d9": "#a78bfa", "#0891b2": "#22d3ee",
};
/** An accent colour readable on the current surface: the same hue, lightened in the dark theme. */
export const accent = (hex: string): string => (currentScheme === "dark" ? DARK_ACCENTS[hex.toLowerCase()] ?? hex : hex);
export const tint = (hex: string): string => (currentScheme === "dark" ? DARK_TINTS[hex.toLowerCase()] ?? hex : hex);

// Rich, saturated gradient stops for hero chrome and data-driven summary cards (info/success/
// warning/danger). Kept deep/dark, not pastel, so white text stays legible on every stop.
export const gradients = {
  hero: ["#0b1120", "#1e1b4b"],
  primary: ["#4f46e5", "#4338ca"],
  info: ["#0ea5e9", "#0369a1"],
  success: ["#10b981", "#047857"],
  warning: ["#f59e0b", "#b45309"],
  danger: ["#f87171", "#b91c1c"],
} as const;

export const spacing = {
  xs: 4,
  sm: 8,
  md: 12,
  lg: 16,
  xl: 20,
  xxl: 28,
  xxxl: 36,
} as const;

export const radius = {
  sm: 8,
  md: 12,
  lg: 16,
  xl: 20,
  pill: 999,
} as const;

export const typography = {
  statNumber: { fontSize: 34, fontWeight: "800" as const },
  display: { fontSize: 26, fontWeight: "800" as const },
  title: { fontSize: 20, fontWeight: "700" as const },
  subtitle: { fontSize: 15, fontWeight: "600" as const },
  body: { fontSize: 14, fontWeight: "400" as const },
  bodyStrong: { fontSize: 14, fontWeight: "700" as const },
  caption: { fontSize: 12, fontWeight: "500" as const },
  label: { fontSize: 12, fontWeight: "700" as const },
};

export const shadow = {
  card: {
    shadowColor: "#0f172a",
    shadowOffset: { width: 0, height: 4 },
    shadowOpacity: 0.06,
    shadowRadius: 10,
    elevation: 2,
  },
  raised: {
    shadowColor: "#0f172a",
    shadowOffset: { width: 0, height: 8 },
    shadowOpacity: 0.12,
    shadowRadius: 18,
    elevation: 6,
  },
} as const;

export const theme = { colors, gradients, spacing, radius, typography, shadow };
export default theme;
