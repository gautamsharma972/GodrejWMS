import { ScrollView, StyleSheet, Text, TouchableOpacity } from "react-native";
import { colors, radius, spacing, typography } from "../../theme";

export interface Chip {
  key: string;
  label: string;
}

interface Props {
  chips: Chip[];
  selectedKey: string;
  onSelect: (key: string) => void;
}

/** A horizontally scrolling single-choice chip row - used for date presets and status filters. */
export function ChipRow({ chips, selectedKey, onSelect }: Props) {
  return (
    <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.row}>
      {chips.map((chip) => {
        const active = chip.key === selectedKey;
        return (
          <TouchableOpacity
            key={chip.key}
            style={[styles.chip, active && styles.chipActive]}
            activeOpacity={0.75}
            onPress={() => onSelect(chip.key)}
            accessibilityRole="button"
            accessibilityState={{ selected: active }}
          >
            <Text style={[styles.text, active && styles.textActive]}>{chip.label}</Text>
          </TouchableOpacity>
        );
      })}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  row: { gap: spacing.sm, paddingVertical: spacing.xs },
  chip: {
    paddingHorizontal: spacing.md,
    minHeight: 40,
    justifyContent: "center",
    paddingVertical: 7,
    borderRadius: radius.lg,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: colors.border,
  },
  chipActive: { backgroundColor: colors.primary, borderColor: colors.primary },
  text: { ...typography.bodyStrong, color: colors.textSecondary },
  textActive: { color: colors.onSolid },
});
