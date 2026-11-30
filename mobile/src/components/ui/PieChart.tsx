import { StyleSheet, Text, View } from "react-native";
import Svg, { Circle, Path } from "react-native-svg";
import { colors, spacing, typography } from "../../theme";

export interface PieSlice {
  name: string;
  value: number;
}

// The same soft, clear colours as the web charts, in a fixed order; a ninth category folds into "Others" (grey).
const PALETTE = ["#5b9df5", "#ff9a5c", "#3cc99c", "#ffc533", "#f478ae", "#86cc5c", "#9d83ee", "#ff7070"];
const OTHERS = "#bfc4cf";
const TOP = 8;

/** The largest few slices and the rest added together as "Others". */
export function topSlices(slices: PieSlice[]): PieSlice[] {
  const ordered = slices.filter((s) => s.value > 0).sort((a, b) => b.value - a.value || a.name.localeCompare(b.name));
  if (ordered.length <= TOP) return ordered;
  return [...ordered.slice(0, TOP), { name: "Others", value: ordered.slice(TOP).reduce((sum, s) => sum + s.value, 0) }];
}

/** A pie with every slice named, with value and share, underneath - nothing depends on colour alone. */
export function PieChart({ slices, format = (v) => v.toLocaleString("en-IN", { maximumFractionDigits: 0 }) }: {
  slices: PieSlice[];
  format?: (value: number) => string;
}) {
  const shown = slices.filter((s) => s.value > 0);
  const total = shown.reduce((sum, s) => sum + s.value, 0);
  if (total <= 0) return <Text style={styles.empty}>Nothing to show for this period.</Text>;

  const color = (slice: PieSlice, index: number) => (slice.name === "Others" ? OTHERS : PALETTE[index % PALETTE.length]);
  let before = 0;
  return (
    <View>
      <View style={styles.chart}>
        <Svg width={180} height={180} viewBox="0 0 100 100">
          {shown.map((slice, index) => {
            const start = (before / total) * 2 * Math.PI - Math.PI / 2;
            before += slice.value;
            if (slice.value >= total) return <Circle key={slice.name} cx={50} cy={50} r={48} fill={color(slice, index)} />;
            const sweep = (slice.value / total) * 2 * Math.PI;
            const end = start + sweep;
            const point = (angle: number) => `${(50 + 48 * Math.cos(angle)).toFixed(3)},${(50 + 48 * Math.sin(angle)).toFixed(3)}`;
            return (
              <Path
                key={slice.name}
                d={`M50,50 L${point(start)} A48,48 0 ${sweep > Math.PI ? 1 : 0} 1 ${point(end)} Z`}
                fill={color(slice, index)}
                stroke="#ffffff"
                strokeWidth={0.9}
              />
            );
          })}
        </Svg>
      </View>
      {shown.map((slice, index) => (
        <View key={slice.name} style={styles.row}>
          <View style={[styles.swatch, { backgroundColor: color(slice, index) }]} />
          <Text style={styles.name} numberOfLines={1}>{slice.name}</Text>
          <Text style={styles.value}>{format(slice.value)}</Text>
          <Text style={styles.share}>{Math.round((slice.value * 1000) / total) / 10}%</Text>
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  chart: { alignItems: "center", marginBottom: spacing.md },
  row: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingVertical: 3 },
  swatch: { width: 11, height: 11, borderRadius: 3 },
  name: { ...typography.caption, color: colors.textPrimary, flex: 1 },
  value: { ...typography.caption, color: colors.textPrimary, fontWeight: "800" },
  share: { ...typography.caption, color: colors.textSecondary, width: 48, textAlign: "right" },
  empty: { ...typography.caption, color: colors.textSecondary, textAlign: "center", paddingVertical: spacing.lg },
});
