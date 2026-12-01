import { useState } from "react";
import { Text, TouchableOpacity, View } from "react-native";
import Svg, { Circle, Path } from "react-native-svg";
import { colors, radius, spacing, typography, themed } from "../../theme";

export interface PieSlice {
  name: string;
  value: number;
}

// The same soft, clear colours as the web charts, in a fixed order; a ninth category folds into "Others" (grey).
const PALETTE = ["#5b9df5", "#ff9a5c", "#3cc99c", "#ffc533", "#f478ae", "#86cc5c", "#9d83ee", "#ff7070"];
const OTHERS = "#bfc4cf";
const TOP = 8;
/** Slices below this share are too thin to tap on a ring, so they are listed as lines instead. */
const MIN_RING_SHARE = 6;
const SIZE = 200;

/** The largest few slices and the rest added together as "Others". */
export function topSlices(slices: PieSlice[]): PieSlice[] {
  const ordered = slices.filter((s) => s.value > 0).sort((a, b) => b.value - a.value || a.name.localeCompare(b.name));
  if (ordered.length <= TOP) return ordered;
  return [...ordered.slice(0, TOP), { name: "Others", value: ordered.slice(TOP).reduce((sum, s) => sum + s.value, 0) }];
}

const point = (angle: number, radiusValue: number) => `${(50 + radiusValue * Math.cos(angle)).toFixed(3)},${(50 + radiusValue * Math.sin(angle)).toFixed(3)}`;

/** One ring segment between the inner and outer radius. */
function segment(start: number, end: number, outer: number, inner: number): string {
  const large = end - start > Math.PI ? 1 : 0;
  return `M${point(start, outer)} A${outer},${outer} 0 ${large} 1 ${point(end, outer)} L${point(end, inner)} A${inner},${inner} 0 ${large} 0 ${point(start, inner)} Z`;
}

/** A tappable ring chart. Tap a segment (or its row) to see its name, value and share in the middle; slices too thin to tap are
 * listed underneath as lines with a bar, and are tappable the same way. Nothing depends on colour alone - every slice is named. */
export function PieChart({ slices, format = (v) => v.toLocaleString("en-IN", { maximumFractionDigits: 0 }) }: {
  slices: PieSlice[];
  format?: (value: number) => string;
}) {
  const [selected, setSelected] = useState<string | null>(null);
  const shown = slices.filter((s) => s.value > 0);
  const total = shown.reduce((sum, s) => sum + s.value, 0);
  if (total <= 0) return <Text style={styles.empty}>Nothing to show for this period.</Text>;

  const share = (slice: PieSlice) => Math.round((slice.value * 1000) / total) / 10;
  const color = (slice: PieSlice, index: number) => (slice.name === "Others" ? OTHERS : PALETTE[index % PALETTE.length]);
  const entries = shown.map((slice, index) => ({ slice, color: color(slice, index), share: share(slice) }));
  const ring = entries.filter((e) => e.share >= MIN_RING_SHARE);
  const lines = entries.filter((e) => e.share < MIN_RING_SHARE);
  const ringTotal = ring.reduce((sum, e) => sum + e.slice.value, 0);
  const pick = (name: string) => setSelected(selected === name ? null : name);
  const current = entries.find((e) => e.slice.name === selected) ?? null;

  let before = 0;
  return (
    <View>
      <View style={styles.chart}>
        <Svg width={SIZE} height={SIZE} viewBox="0 0 100 100">
          {ring.length === 1 ? (
            <Circle cx={50} cy={50} r={39} stroke={ring[0].color} strokeWidth={18} fill="none" onPress={() => pick(ring[0].slice.name)} />
          ) : ring.map((e) => {
            const start = (before / ringTotal) * 2 * Math.PI - Math.PI / 2;
            before += e.slice.value;
            const end = start + (e.slice.value / ringTotal) * 2 * Math.PI;
            const on = selected === e.slice.name;
            return (
              <Path
                key={e.slice.name}
                d={segment(start, end - 0.012, on ? 49 : 46, 29)}
                fill={e.color}
                opacity={selected && !on ? 0.4 : 1}
                onPress={() => pick(e.slice.name)}
              />
            );
          })}
        </Svg>
        <View style={styles.centre} pointerEvents="none">
          <Text style={styles.centreName} numberOfLines={2}>{current ? current.slice.name : "Total"}</Text>
          <Text style={styles.centreValue} numberOfLines={1} adjustsFontSizeToFit>{format(current ? current.slice.value : total)}</Text>
          {current ? <Text style={styles.centreShare}>{current.share}%</Text> : null}
        </View>
      </View>

      {ring.map((e) => {
        const on = selected === e.slice.name;
        return (
          <TouchableOpacity key={e.slice.name} style={[styles.row, on && styles.rowOn]} onPress={() => pick(e.slice.name)} accessibilityRole="button"
            accessibilityState={{ selected: on }} accessibilityLabel={`${e.slice.name}, ${format(e.slice.value)}, ${e.share} percent`}>
            <View style={[styles.swatch, { backgroundColor: e.color }]} />
            <Text style={styles.name} numberOfLines={1}>{e.slice.name}</Text>
            <Text style={styles.value}>{format(e.slice.value)}</Text>
            <Text style={styles.share}>{e.share}%</Text>
          </TouchableOpacity>
        );
      })}

      {lines.length > 0 ? (
        <View style={styles.small}>
          <Text style={styles.smallTitle}>Smaller shares</Text>
          {lines.map((e) => {
            const on = selected === e.slice.name;
            return (
              <TouchableOpacity key={e.slice.name} style={[styles.line, on && styles.rowOn]} onPress={() => pick(e.slice.name)} accessibilityRole="button"
                accessibilityState={{ selected: on }} accessibilityLabel={`${e.slice.name}, ${format(e.slice.value)}, ${e.share} percent`}>
                <View style={styles.lineHead}>
                  <Text style={styles.name} numberOfLines={1}>{e.slice.name}</Text>
                  <Text style={styles.value}>{format(e.slice.value)}</Text>
                  <Text style={styles.share}>{e.share}%</Text>
                </View>
                <View style={styles.track}>
                  <View style={[styles.fill, { width: `${Math.max(2, (e.slice.value / lines[0].slice.value) * 100)}%`, backgroundColor: e.color }]} />
                </View>
              </TouchableOpacity>
            );
          })}
        </View>
      ) : null}
    </View>
  );
}

const styles = themed(() => ({
  chart: { alignItems: "center", justifyContent: "center", marginBottom: spacing.md, alignSelf: "center", width: SIZE, height: SIZE },
  centre: { position: "absolute", width: SIZE * 0.5, alignItems: "center", justifyContent: "center" },
  centreName: { ...typography.caption, color: colors.textSecondary, textAlign: "center" },
  centreValue: { fontSize: 20, fontWeight: "800", color: colors.textPrimary },
  centreShare: { ...typography.label, color: colors.textSecondary },
  row: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingVertical: 6, paddingHorizontal: spacing.xs, borderRadius: radius.sm },
  rowOn: { backgroundColor: colors.surfaceAlt },
  swatch: { width: 11, height: 11, borderRadius: 3 },
  name: { ...typography.caption, color: colors.textPrimary, flex: 1 },
  value: { ...typography.caption, color: colors.textPrimary, fontWeight: "800" },
  share: { ...typography.caption, color: colors.textSecondary, width: 48, textAlign: "right" },
  small: { marginTop: spacing.sm, borderTopWidth: 1, borderTopColor: colors.border, paddingTop: spacing.sm },
  smallTitle: { ...typography.label, color: colors.textMuted, textTransform: "uppercase", letterSpacing: 0.5, marginBottom: 2 },
  line: { paddingVertical: 6, paddingHorizontal: spacing.xs, borderRadius: radius.sm },
  lineHead: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  track: { height: 6, borderRadius: radius.pill, backgroundColor: colors.surfaceAlt, overflow: "hidden", marginTop: 4 },
  fill: { height: 6, borderRadius: radius.pill },
  empty: { ...typography.caption, color: colors.textSecondary, textAlign: "center", paddingVertical: spacing.lg },
}));
