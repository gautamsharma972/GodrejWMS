import { useMemo, useState } from "react";
import { FlatList, Text, TouchableOpacity, View } from "react-native";
import Svg, { Circle, Path } from "react-native-svg";
import { colors, radius, shadow, spacing, themed, typography } from "../../theme";
import type { StockAgingRowDto } from "../../types/api";
import { AppIcon } from "../ui/AppIcon";
import { BottomSheet } from "../ui/BottomSheet";
import { SearchField } from "../ui/SearchField";
import { SectionHeader } from "./DashboardParts";

/** The same age groups and colours as the web dashboard: fresh (green) to old (coral). */
const BUCKETS = ["0-30 days", "31-60 days", "61-90 days", "90+ days"];
const BUCKET_COLORS = ["#3cc99c", "#5b9df5", "#ffc533", "#ff7070"];
const fmt = (n: number) => n.toLocaleString("en-IN", { maximumFractionDigits: 0 });
const DONUT = 190;
const point = (angle: number, radiusValue: number) => `${(50 + radiusValue * Math.cos(angle)).toFixed(3)},${(50 + radiusValue * Math.sin(angle)).toFixed(3)}`;
/** One ring segment between the inner and outer radius. */
function ringSegment(start: number, end: number, outer: number, inner: number): string {
  const large = end - start > Math.PI ? 1 : 0;
  return `M${point(start, outer)} A${outer},${outer} 0 ${large} 1 ${point(end, outer)} L${point(end, inner)} A${inner},${inner} 0 ${large} 0 ${point(start, inner)} Z`;
}

type Sheet = "brand" | "aop" | "material" | null;

interface Option { key: string; label: string; detail?: string }

/** A pick-one list in a sheet, with a search box once it gets long. */
function PickerSheet({ visible, title, options, allLabel, onClose, onSelect }: {
  visible: boolean; title: string; options: Option[]; allLabel: string; onClose: () => void; onSelect: (key: string) => void;
}) {
  const [query, setQuery] = useState("");
  const needle = query.trim().toLowerCase();
  const shown = needle ? options.filter((o) => `${o.label} ${o.detail ?? ""}`.toLowerCase().includes(needle)) : options;
  const close = () => { setQuery(""); onClose(); };
  return (
    <BottomSheet visible={visible} title={title} onClose={close} maxHeightPercent={75}>
      {options.length > 8 ? <SearchField value={query} onChangeText={setQuery} placeholder="Search" autoCorrect={false} /> : null}
      <FlatList
        data={[{ key: "", label: allLabel } as Option, ...shown.slice(0, 200)]}
        keyExtractor={(o) => o.key || "all"}
        keyboardShouldPersistTaps="handled"
        renderItem={({ item }) => (
          <TouchableOpacity style={styles.option} onPress={() => { setQuery(""); onSelect(item.key); }} accessibilityRole="button">
            <Text style={[styles.optionLabel, !item.key && styles.optionAll]} numberOfLines={2}>{item.label}</Text>
            {item.detail ? <Text style={styles.optionDetail}>{item.detail}</Text> : null}
          </TouchableOpacity>
        )}
      />
    </BottomSheet>
  );
}

function FilterButton({ icon, label, active, onPress, onClear }: {
  icon: "pricetags-outline" | "layers-outline" | "cube-outline"; label: string; active: boolean; onPress: () => void; onClear?: () => void;
}) {
  return (
    <TouchableOpacity style={[styles.chip, active && styles.chipOn]} onPress={onPress} accessibilityRole="button" accessibilityLabel={label}>
      <AppIcon name={icon} size={15} color={active ? colors.primaryLink : colors.textSecondary} />
      <Text style={[styles.chipText, active && styles.chipTextOn]} numberOfLines={1}>{label}</Text>
      {onClear ? (
        <TouchableOpacity onPress={onClear} hitSlop={8} accessibilityRole="button" accessibilityLabel="Clear">
          <AppIcon name="close-circle" size={16} color={colors.primaryLink} />
        </TouchableOpacity>
      ) : <AppIcon name="chevron-down" size={13} color={colors.textMuted} />}
    </TouchableOpacity>
  );
}

/** Stock on hand by age group, filtered by Brand code, AOP code and material - the web dashboard's "Stock Ageing" as a stacked bar with the
 * boxes inside it and a small table underneath. The rows come from the server once; filtering and adding up happen here, like on the web. */
export function StockAgeing({ rows }: { rows: StockAgingRowDto[] }) {
  const [brand, setBrand] = useState("");
  const [aop, setAop] = useState("");
  const [material, setMaterial] = useState("");
  const [sheet, setSheet] = useState<Sheet>(null);
  // The age group highlighted by tapping its slice or its row.
  const [picked, setPicked] = useState<string | null>(null);

  const ofBrand = useMemo(() => rows.filter((r) => !brand || r.brandCode === brand), [rows, brand]);
  const ofAop = useMemo(() => ofBrand.filter((r) => !aop || r.aopCode === aop), [ofBrand, aop]);
  const shown = useMemo(() => ofAop.filter((r) => !material || String(r.materialNumber) === material), [ofAop, material]);

  const brands = useMemo(() => [...new Set(rows.map((r) => r.brandCode))].sort((a, b) => a.localeCompare(b)), [rows]);
  const aops = useMemo(() => [...new Set(ofBrand.map((r) => r.aopCode))].sort((a, b) => a.localeCompare(b)), [ofBrand]);
  const materials = useMemo(() => {
    const byCode = new Map<number, { description: string; boxes: number }>();
    for (const r of ofAop) {
      const cur = byCode.get(r.materialNumber);
      byCode.set(r.materialNumber, { description: r.materialDescription, boxes: (cur?.boxes ?? 0) + r.boxes });
    }
    return [...byCode].sort((a, b) => b[1].boxes - a[1].boxes).map(([code, m]) => ({ key: String(code), label: String(code), detail: `${m.description.replace(/\s+/g, " ").trim()} · ${fmt(m.boxes)} boxes` }));
  }, [ofAop]);

  const buckets = BUCKETS.map((name, i) => ({ name, color: BUCKET_COLORS[i], boxes: shown.filter((r) => r.ageBucket === name).reduce((s, r) => s + r.boxes, 0) }));
  const total = buckets.reduce((s, b) => s + b.boxes, 0);
  const present = buckets.filter((b) => b.boxes > 0);
  const filtered = brand !== "" || aop !== "" || material !== "";
  const only = material ? shown[0] : null;
  const pick = (name: string) => setPicked(picked === name ? null : name);
  const current = buckets.find((x) => x.name === picked && x.boxes > 0) ?? null;

  const pickBrand = (key: string) => {
    setBrand(key);
    // An AOP code or material the new brand does not have would show nothing.
    if (aop && !rows.some((r) => (!key || r.brandCode === key) && r.aopCode === aop)) setAop("");
    setMaterial("");
    setSheet(null);
  };
  const pickAop = (key: string) => { setAop(key); setMaterial(""); setSheet(null); };
  const clear = () => { setBrand(""); setAop(""); setMaterial(""); setPicked(null); };

  return (
    <View>
      <SectionHeader title="Stock ageing" caption="Live snapshot · age from the manufacturing month" />
      {rows.length === 0 ? (
        <View style={styles.card}><Text style={styles.empty}>No stock recorded yet.</Text></View>
      ) : (
        <View style={styles.card}>
          <View style={styles.chips}>
            <FilterButton icon="pricetags-outline" label={brand || "All brands"} active={brand !== ""} onPress={() => setSheet("brand")} onClear={brand ? () => pickBrand("") : undefined} />
            <FilterButton icon="layers-outline" label={aop || "All AOP codes"} active={aop !== ""} onPress={() => setSheet("aop")} onClear={aop ? () => pickAop("") : undefined} />
            <FilterButton icon="cube-outline" label={material || "All materials"} active={material !== ""} onPress={() => setSheet("material")} onClear={material ? () => setMaterial("") : undefined} />
            {filtered ? (
              <TouchableOpacity onPress={clear} hitSlop={8} accessibilityRole="button"><Text style={styles.clear}>Clear filters</Text></TouchableOpacity>
            ) : null}
          </View>

          {only ? <Text style={styles.onlyLine} numberOfLines={2}>{only.materialNumber} · {only.materialDescription.replace(/\s+/g, " ").trim()}</Text> : null}

          {shown.length === 0 || total <= 0 ? (
            <Text style={styles.empty}>No stock matches these filters.</Text>
          ) : (
            <>
              <View style={styles.donut} accessible accessibilityLabel={`Stock by age: ${buckets.map((x) => `${x.name} ${fmt(x.boxes)} boxes`).join(", ")}`}>
                <Svg width={DONUT} height={DONUT} viewBox="0 0 100 100">
                  {present.length === 1 ? (
                    <Circle cx={50} cy={50} r={39} stroke={present[0].color} strokeWidth={18} fill="none" onPress={() => pick(present[0].name)} />
                  ) : present.map((b) => {
                    const before = present.slice(0, present.indexOf(b)).reduce((sum, x) => sum + x.boxes, 0);
                    const start = (before / total) * 2 * Math.PI - Math.PI / 2;
                    const end = start + (b.boxes / total) * 2 * Math.PI;
                    const on = picked === b.name;
                    return (
                      <Path
                        key={b.name}
                        d={ringSegment(start, end - 0.012, on ? 49 : 46, 29)}
                        fill={b.color}
                        opacity={picked && !on ? 0.4 : 1}
                        onPress={() => pick(b.name)}
                      />
                    );
                  })}
                </Svg>
                <View style={styles.centre} pointerEvents="none">
                  <Text style={styles.centreName}>{current ? current.name : "Total"}</Text>
                  <Text style={styles.centreValue} numberOfLines={1} adjustsFontSizeToFit>{fmt(current ? current.boxes : total)}</Text>
                  {current ? <Text style={styles.centreShare}>{Math.round((current.boxes * 1000) / total) / 10}%</Text> : <Text style={styles.centreShare}>boxes</Text>}
                </View>
              </View>
              <View style={styles.table}>
                {buckets.map((b) => (
                  <TouchableOpacity key={b.name} style={[styles.row, picked === b.name && styles.rowOn]} onPress={() => pick(b.name)} disabled={b.boxes <= 0} accessibilityRole="button"
                    accessibilityLabel={`${b.name}, ${fmt(b.boxes)} boxes`}>
                    <View style={[styles.dot, { backgroundColor: b.color }]} />
                    <Text style={styles.rowName}>{b.name}</Text>
                    <Text style={styles.rowBoxes}>{fmt(b.boxes)}</Text>
                    <Text style={styles.rowPercent}>{Math.round((b.boxes * 1000) / total) / 10}%</Text>
                  </TouchableOpacity>
                ))}
                <View style={[styles.row, styles.totalRow]}>
                  <Text style={[styles.rowName, styles.totalText]}>Total</Text>
                  <Text style={[styles.rowBoxes, styles.totalText]}>{fmt(total)}</Text>
                  <Text style={styles.rowPercent} />
                </View>
              </View>
            </>
          )}
        </View>
      )}

      <PickerSheet visible={sheet === "brand"} title="Brand code" allLabel="All brands" options={brands.map((b) => ({ key: b, label: b }))} onClose={() => setSheet(null)} onSelect={pickBrand} />
      <PickerSheet visible={sheet === "aop"} title="AOP code" allLabel="All AOP codes" options={aops.map((a) => ({ key: a, label: a }))} onClose={() => setSheet(null)} onSelect={pickAop} />
      <PickerSheet visible={sheet === "material"} title="Material code" allLabel="All materials" options={materials} onClose={() => setSheet(null)} onSelect={(k) => { setMaterial(k); setSheet(null); }} />
    </View>
  );
}

const styles = themed(() => ({
  card: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, gap: spacing.md, ...shadow.card },
  chips: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", gap: spacing.sm },
  chip: { flexDirection: "row", alignItems: "center", gap: 5, maxWidth: "100%", paddingVertical: spacing.sm, paddingHorizontal: 10, borderRadius: radius.pill, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surfaceAlt },
  chipOn: { backgroundColor: colors.primarySoft, borderColor: colors.primary },
  chipText: { ...typography.label, color: colors.textPrimary, flexShrink: 1 },
  chipTextOn: { color: colors.primaryText },
  clear: { ...typography.label, color: colors.primaryLink },
  onlyLine: { ...typography.caption, color: colors.textSecondary },
  empty: { ...typography.body, color: colors.textSecondary },
  donut: { alignSelf: "center", alignItems: "center", justifyContent: "center", width: DONUT, height: DONUT },
  centre: { position: "absolute", width: DONUT * 0.5, alignItems: "center", justifyContent: "center" },
  centreName: { ...typography.caption, color: colors.textSecondary, textAlign: "center" },
  centreValue: { fontSize: 20, fontWeight: "800", color: colors.textPrimary },
  centreShare: { ...typography.label, color: colors.textSecondary },
  table: { gap: 2 },
  row: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingVertical: 6, paddingHorizontal: spacing.xs, borderRadius: radius.sm },
  rowOn: { backgroundColor: colors.surfaceAlt },
  dot: { width: 10, height: 10, borderRadius: 5 },
  rowName: { ...typography.body, color: colors.textPrimary, flex: 1 },
  rowBoxes: { ...typography.bodyStrong, color: colors.textPrimary, minWidth: 70, textAlign: "right" },
  rowPercent: { ...typography.caption, color: colors.textMuted, width: 48, textAlign: "right" },
  totalRow: { borderTopWidth: 1, borderTopColor: colors.border, marginTop: 2, paddingTop: spacing.sm },
  totalText: { ...typography.bodyStrong, color: colors.textPrimary },
  option: { paddingVertical: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border },
  optionLabel: { ...typography.bodyStrong, color: colors.textPrimary },
  optionAll: { color: colors.primaryLink },
  optionDetail: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
}));
