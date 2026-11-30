import { StyleSheet, Text, TouchableOpacity, View } from "react-native";
import { colors, radius, spacing, typography } from "../../theme";

interface Props {
  message: string;
  onRetry?: () => void;
}

/** The one inline "this failed" notice: announced to screen readers as an alert, with a retry. Lists use it so a network failure is never
 * mistaken for an empty queue. */
export function ErrorBanner({ message, onRetry }: Props) {
  return (
    <View style={styles.banner} accessibilityRole="alert" accessibilityLiveRegion="polite">
      <Text style={styles.text}>{message}</Text>
      {onRetry ? (
        <TouchableOpacity onPress={onRetry} hitSlop={10} accessibilityRole="button" accessibilityLabel="Try again" style={styles.retry}>
          <Text style={styles.retryText}>Try again</Text>
        </TouchableOpacity>
      ) : null}
    </View>
  );
}

const styles = StyleSheet.create({
  banner: { backgroundColor: colors.dangerSoft, borderRadius: radius.lg, padding: spacing.md, marginBottom: spacing.md },
  text: { ...typography.body, color: colors.dangerText },
  retry: { minHeight: 44, justifyContent: "center", alignSelf: "flex-start" },
  retryText: { ...typography.bodyStrong, color: colors.dangerText, textDecorationLine: "underline" },
});
