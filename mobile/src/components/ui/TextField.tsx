import { Text, TextInput, View, type TextInputProps } from "react-native";
import { colors, radius, spacing, typography, themed } from "../../theme";

interface Props extends TextInputProps {
  label?: string;
  error?: string | null;
  size?: "md" | "lg";
}

export function TextField({ label, error, size = "md", style, ...inputProps }: Props) {
  return (
    <View style={styles.wrap}>
      {label ? <Text style={styles.label}>{label}</Text> : null}
      <TextInput
        style={[styles.input, size === "lg" && styles.inputLg, error ? styles.inputError : null, style]}
        placeholderTextColor={colors.textMuted}
        {...inputProps}
      />
      {error ? <Text style={styles.error}>{error}</Text> : null}
    </View>
  );
}

const styles = themed(() => ({
  wrap: { marginBottom: spacing.md },
  label: { ...typography.caption, color: colors.textSecondary, marginBottom: spacing.xs, fontWeight: "700" },
  input: {
    borderWidth: 1.5,
    borderColor: colors.border,
    borderRadius: radius.md,
    paddingHorizontal: spacing.lg,
    paddingVertical: 12,
    fontSize: 15,
    backgroundColor: colors.surface,
    color: colors.textPrimary,
  },
  inputLg: { paddingVertical: 16, fontSize: 17 },
  inputError: { borderColor: colors.danger },
  error: { color: colors.danger, fontSize: 12, marginTop: spacing.xs, fontWeight: "600" },
}));
