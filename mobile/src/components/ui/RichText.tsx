import type { ReactNode } from "react";
import { Text, View } from "react-native";
import { colors, spacing, typography, themed } from "../../theme";

/** **bold** and `code` inside one line. */
function inline(text: string, keyPrefix: string): ReactNode[] {
  return text
    .split(/(\*\*[^*]+\*\*|`[^`]+`)/g)
    .filter((p) => p.length > 0)
    .map((p, i) =>
      p.startsWith("**") && p.endsWith("**") ? (
        <Text key={`${keyPrefix}${i}`} style={styles.bold}>
          {p.slice(2, -2)}
        </Text>
      ) : p.startsWith("`") && p.endsWith("`") ? (
        <Text key={`${keyPrefix}${i}`} style={styles.code}>
          {p.slice(1, -1)}
        </Text>
      ) : (
        p
      ),
    );
}

/** Nexa's light markdown (paragraphs, headings, bullets, numbered lists, **bold**, `code`, simple tables) as native text. */
export function RichText({ text, color }: { text: string; color?: string }) {
  const lines = text.replace(/\r/g, "").split("\n");
  const base = [styles.text, color ? { color } : null];
  return (
    <View>
      {lines.map((line, i) => {
        const key = `l${i}`;
        if (line.trim() === "") return <View key={key} style={styles.gap} />;
        if (/^\s*\|?[\s:\-|]+\|?\s*$/.test(line) && line.includes("-")) return null; // table separator row
        const heading = /^#{1,4}\s+(.*)$/.exec(line);
        if (heading) return <Text key={key} style={[...base, styles.heading]}>{inline(heading[1], key)}</Text>;
        if (line.trim().startsWith("|")) {
          const cells = line.trim().replace(/^\||\|$/g, "").split("|").map((c) => c.trim());
          return <Text key={key} style={base}>{inline(cells.join("  ·  "), key)}</Text>;
        }
        const item = /^(\s*)([-*•]|\d+[.)])\s+(.*)$/.exec(line);
        if (item) {
          const level = Math.floor(item[1].length / 2);
          const marker = /\d/.test(item[2]) ? item[2] : "•";
          return (
            <View key={key} style={[styles.row, { paddingLeft: level * spacing.md }]}>
              <Text style={[...base, styles.marker]}>{marker}</Text>
              <Text style={[...base, styles.flex]}>{inline(item[3], key)}</Text>
            </View>
          );
        }
        return <Text key={key} style={base}>{inline(line.trim(), key)}</Text>;
      })}
    </View>
  );
}

const styles = themed(() => ({
  text: { ...typography.body, color: colors.textPrimary, lineHeight: 22 },
  bold: { fontWeight: "700" },
  code: { backgroundColor: colors.primarySoft, color: colors.primaryText },
  heading: { fontWeight: "700", marginTop: spacing.sm },
  gap: { height: spacing.sm },
  row: { flexDirection: "row", marginTop: 2 },
  marker: { width: 20, color: colors.textSecondary },
  flex: { flex: 1 },
}));
