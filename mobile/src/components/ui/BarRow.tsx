import { StyleSheet, Text, TouchableOpacity, View } from "react-native";
import { colors, radius, spacing, typography } from "../../theme";

interface Props {
  label: string;
  /** 0-100; values outside are clamped. */
  percent: number;
  valueText: string;
  color?: string;
  onPress?: () => void;
}

/** A labelled horizontal bar drawn with plain Views (no chart library, so it needs no native build). */
export function BarRow({ label, percent, valueText, color = colors.primary, onPress }: Props) {
  const width = Math.max(0, Math.min(100, Number.isFinite(percent) ? percent : 0));
  const Wrapper = onPress ? TouchableOpacity : View;
  return (
    <Wrapper style={styles.row} {...(onPress ? { onPress, activeOpacity: 0.7, accessibilityRole: "button" as const } : {})}>
      <View style={styles.head}>
        <Text style={styles.label} numberOfLines={1}>{label}</Text>
        <Text style={styles.value}>{valueText}</Text>
      </View>
      <View style={styles.track}>
        <View style={[styles.fill, { width: `${width}%`, backgroundColor: color }]} />
      </View>
    </Wrapper>
  );
}

const styles = StyleSheet.create({
  row: { marginBottom: spacing.md },
  head: { flexDirection: "row", justifyContent: "space-between", marginBottom: 4 },
  label: { ...typography.bodyStrong, color: colors.textPrimary, flex: 1, paddingRight: spacing.sm },
  value: { ...typography.body, color: colors.textSecondary },
  track: { height: 8, borderRadius: radius.pill ?? 8, backgroundColor: colors.surfaceAlt, overflow: "hidden" },
  fill: { height: 8, borderRadius: radius.pill ?? 8 },
});
