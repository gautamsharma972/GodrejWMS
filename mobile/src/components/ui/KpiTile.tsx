import { Text, TouchableOpacity, View } from "react-native";
import { AppIcon } from "./AppIcon";
import { colors, radius, shadow, spacing, typography, themed, lazyTheme } from "../../theme";

export type KpiTone = "primary" | "success" | "warning" | "danger" | "info";

const toneColor = lazyTheme((): Record<KpiTone, string> => ({
  primary: colors.primary,
  success: colors.success,
  warning: colors.warning,
  danger: colors.danger,
  info: colors.info,
}));

interface Props {
  label: string;
  value: string;
  hint?: string;
  tone?: KpiTone;
  /** Makes the tile tappable (shows a chevron) - used to open the detail behind the number. */
  onPress?: () => void;
}

/** One headline number (label, big value, optional hint) - the unit the dashboard and report summaries are built from. */
export function KpiTile({ label, value, hint, tone = "primary", onPress }: Props) {
  const Wrapper = onPress ? TouchableOpacity : View;
  return (
    <Wrapper
      style={styles.tile}
      {...(onPress
        ? { onPress, activeOpacity: 0.75, accessibilityRole: "button" as const, accessibilityLabel: `${label}: ${value}${hint ? `, ${hint}` : ""}. Opens details` }
        : { accessible: true, accessibilityLabel: `${label}: ${value}${hint ? `, ${hint}` : ""}` })}
    >
      {/* The clip lives on an inner view so the outer one can still cast its shadow on iOS. */}
      <View style={styles.clip}>
        <View style={[styles.accent, { backgroundColor: toneColor[tone] }]} />
        <Text style={styles.label} numberOfLines={2} maxFontSizeMultiplier={1.3}>{label}</Text>
        <Text style={styles.value} numberOfLines={1} adjustsFontSizeToFit maxFontSizeMultiplier={1.3}>{value}</Text>
        {hint ? <Text style={styles.hint} numberOfLines={2}>{hint}</Text> : null}
        {onPress ? <View style={styles.chevron}><AppIcon name="chevron-forward" size={14} color={colors.textMuted} /></View> : null}
      </View>
    </Wrapper>
  );
}

const styles = themed(() => ({
  tile: {
    flexGrow: 1,
    flexBasis: "46%",
    backgroundColor: colors.surface,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    ...shadow.card,
  },
  clip: { padding: spacing.md, borderRadius: radius.lg, overflow: "hidden" },
  accent: { position: "absolute", left: 0, top: 0, bottom: 0, width: 4 },
  label: { ...typography.label, color: colors.textSecondary, textTransform: "uppercase", letterSpacing: 0.4, marginLeft: spacing.xs },
  value: { fontSize: 24, fontWeight: "800", color: colors.textPrimary, marginTop: spacing.xs, marginLeft: spacing.xs },
  chevron: { position: "absolute", right: spacing.sm, top: spacing.sm },
  hint: { ...typography.caption, color: colors.textMuted, marginTop: 2, marginLeft: spacing.xs },
}));
