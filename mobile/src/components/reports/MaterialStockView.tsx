import { useNavigation } from "expo-router";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ActivityIndicator, FlatList, RefreshControl, Text, TouchableOpacity, View } from "react-native";
import { downloadReport, getReport, getReportWarehouses, type ReportQuery } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { colors, radius, spacing, typography, themed, lazyTheme } from "../../theme";
import type { WarehouseOption } from "../../types/api";
import { num, type ReportDef } from "../../reports/definitions";
import { saveAndShareXlsx } from "../../utils/saveAndShare";
import { AppIcon } from "../ui/AppIcon";
import { EmptyState } from "../ui/EmptyState";
import { OptionListSheet } from "../ui/OptionListSheet";
import { PivotPager } from "../ui/PivotPager";
import { Screen } from "../ui/Screen";
import { SearchField } from "../ui/SearchField";
import { SkeletonList } from "../ui/Skeleton";

interface StockLine { pkm: string; order: number; boxes: number; inStock: number; gitIn: number; gitOut: number }
interface StockGroup { code: string; description: string; mrp: number; boxes: number; inStock: number; gitIn: number; gitOut: number; lines: StockLine[] }

const numberOf = (value: unknown) => (Number.isFinite(Number(value)) ? Number(value) : 0);
const textOf = (value: unknown) => (value === null || value === undefined ? "" : String(value));

/** 202608 -> "AUG|2026". */
function pkmLabel(value: unknown): string {
  const n = Number(value);
  if (!Number.isFinite(n) || n <= 0) return "";
  const names = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
  return `${names[(n % 100) - 1] ?? n % 100}|${Math.floor(n / 100)}`.toUpperCase();
}

/** The material stock rows grouped by material - one card per material with its PKM lines inside - biggest stock first. */
function groupStock(data: unknown): StockGroup[] {
  const groups = new Map<string, StockGroup>();
  for (const r of Array.isArray(data) ? (data as Record<string, unknown>[]) : []) {
    const code = textOf(r.materialCode);
    let g = groups.get(code);
    if (!g) {
      g = { code, description: textOf(r.materialDescription).replace(/\s+/g, " ").trim(), mrp: numberOf(r.mrp), boxes: 0, inStock: 0, gitIn: 0, gitOut: 0, lines: [] };
      groups.set(code, g);
    }
    const line: StockLine = {
      pkm: numberOf(r.pkm) > 0 ? pkmLabel(r.pkm) : textOf(r.pkm), order: numberOf(r.pkm),
      boxes: numberOf(r.boxQuantity), inStock: numberOf(r.inStockBoxes), gitIn: numberOf(r.gitInBoxes), gitOut: numberOf(r.gitOutBoxes),
    };
    g.lines.push(line);
    g.boxes += line.boxes;
    g.inStock += line.inStock;
    g.gitIn += line.gitIn;
    g.gitOut += line.gitOut;
  }
  return [...groups.values()].sort((a, b) => b.boxes - a.boxes);
}

const STOCK_COLORS = lazyTheme(() => ({ inStock: colors.primary, gitIn: colors.accent2, gitOut: colors.warning }));

function Legend({ color, label }: { color: string; label: string }) {
  return (
    <View style={styles.legendItem}>
      <View style={[styles.legendDot, { backgroundColor: color }]} />
      <Text style={styles.legendText}>{label}</Text>
    </View>
  );
}

/** A stacked bar of In stock / GIT in / GIT out whose length compares the material with the biggest one on the page. */
function StockBar({ group, scale }: { group: StockGroup; scale: number }) {
  const parts = [
    { key: "in", value: group.inStock || (group.gitIn + group.gitOut === 0 ? group.boxes : 0), color: STOCK_COLORS.inStock },
    { key: "gin", value: group.gitIn, color: STOCK_COLORS.gitIn },
    { key: "gout", value: group.gitOut, color: STOCK_COLORS.gitOut },
  ].filter((p) => p.value > 0);
  return (
    <View style={styles.track}>
      <View style={[styles.bar, { width: `${Math.max(4, Math.min(100, scale * 100))}%` }]}>
        {parts.map((p, i) => <View key={p.key} style={{ flex: p.value, backgroundColor: p.color, marginLeft: i === 0 ? 0 : 2 }} />)}
      </View>
    </View>
  );
}

function MaterialCard({ group, biggest }: { group: StockGroup; biggest: number }) {
  const [open, setOpen] = useState(false);
  const widest = Math.max(1, ...group.lines.map((l) => l.boxes));
  // Oldest manufacturing month first - the order stock is picked in.
  const lines = [...group.lines].sort((a, b) => a.order - b.order);
  return (
    <TouchableOpacity style={styles.card} onPress={() => setOpen(!open)} activeOpacity={0.85} accessibilityRole="button" accessibilityState={{ expanded: open }}>
      <View style={styles.top}>
        <View style={styles.flex}>
          <Text style={styles.title} numberOfLines={2}>{group.description || group.code}</Text>
          <Text style={styles.meta}>{group.code}{group.mrp > 0 ? ` · MRP ₹${num(group.mrp)}` : ""}</Text>
        </View>
        <View style={styles.total}>
          <Text style={styles.totalText}>{num(group.boxes, 0)}</Text>
          <Text style={styles.meta}>boxes</Text>
        </View>
      </View>
      <StockBar group={group} scale={group.boxes / Math.max(1, biggest)} />
      <View style={styles.bottom}>
        <View style={styles.legend}>
          {group.inStock > 0 ? <Legend color={STOCK_COLORS.inStock} label={`In stock ${num(group.inStock, 0)}`} /> : null}
          {group.gitIn > 0 ? <Legend color={STOCK_COLORS.gitIn} label={`GIT in ${num(group.gitIn, 0)}`} /> : null}
          {group.gitOut > 0 ? <Legend color={STOCK_COLORS.gitOut} label={`GIT out ${num(group.gitOut, 0)}`} /> : null}
        </View>
        <Text style={styles.meta}>{group.lines.length} PKM</Text>
        <AppIcon name={open ? "chevron-up" : "chevron-down"} size={16} color={colors.textMuted} />
      </View>
      {open ? (
        <View style={styles.pkmList}>
          {lines.map((l) => (
            <View key={l.pkm || String(l.order)} style={styles.pkmRow}>
              <Text style={styles.pkmLabel}>{l.pkm || "-"}</Text>
              <View style={styles.pkmBarWrap}>
                <View style={styles.pkmTrack}><View style={[styles.pkmFill, { width: `${Math.max(3, (l.boxes / widest) * 100)}%` }]} /></View>
                {l.gitIn > 0 || l.gitOut > 0 ? (
                  <Text style={styles.meta}>
                    {[l.inStock > 0 ? `In stock ${num(l.inStock, 0)}` : "", l.gitIn > 0 ? `GIT in ${num(l.gitIn, 0)}` : "", l.gitOut > 0 ? `GIT out ${num(l.gitOut, 0)}` : ""].filter(Boolean).join(" · ")}
                  </Text>
                ) : null}
              </View>
              <Text style={styles.pkmBoxes}>{num(l.boxes, 0)}</Text>
            </View>
          ))}
        </View>
      ) : null}
    </TouchableOpacity>
  );
}

/** Material stock: swipe between All / In stock / GIT in / GIT out; each page lists one card per material. All four lists load together so a
 * swipe never waits. */
export function MaterialStockView({ def }: { def: ReportDef }) {
  const { token, permissions } = useAuth();
  const navigation = useNavigation();
  useLayoutEffect(() => {
    navigation.setOptions({ title: def.title });
  }, [navigation, def.title]);
  const canExport = permissions.includes("Reports.Export");
  const statuses = def.statusOptions ?? [{ key: "", label: "All" }];

  const [warehouses, setWarehouses] = useState<WarehouseOption[]>([]);
  const [warehouseId, setWarehouseId] = useState(0);
  const [warehouseSheet, setWarehouseSheet] = useState(false);
  const [search, setSearch] = useState("");
  const [active, setActive] = useState(statuses[0].key);
  const [raw, setRaw] = useState<Record<string, unknown>>({});
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [exporting, setExporting] = useState(false);
  const request = useRef(0);

  useEffect(() => {
    if (!token) return;
    getReportWarehouses(token).then(setWarehouses).catch(() => setWarehouses([]));
  }, [token]);

  const baseQuery = useCallback((): ReportQuery => {
    const q: ReportQuery = {};
    if (warehouseId > 0) q.warehouseId = warehouseId;
    if (search.trim()) q.search = search.trim();
    return q;
  }, [warehouseId, search]);

  const load = useCallback(async (mode: "initial" | "refresh") => {
    if (!token) return;
    const id = ++request.current;
    if (mode === "initial") setLoading(true); else setRefreshing(true);
    setError(null);
    try {
      const results = await Promise.all(statuses.map(async (s) => [s.key, await getReport<unknown>(token, def.path, { ...baseQuery(), ...(s.key ? { status: s.key } : {}) })] as const));
      if (id !== request.current) return;
      setRaw(Object.fromEntries(results));
    } catch (e) {
      if (id === request.current) setError(e instanceof Error ? e.message : "Could not load this report.");
    } finally {
      if (id === request.current) { setLoading(false); setRefreshing(false); }
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [token, def.path, baseQuery]);

  // Reload when the warehouse or search changes; typed text is debounced so each keystroke is not a request.
  useEffect(() => {
    const timer = setTimeout(() => void load("initial"), 350);
    return () => clearTimeout(timer);
  }, [load]);

  const groups = useMemo(() => Object.fromEntries(statuses.map((s) => [s.key, groupStock(raw[s.key])])) as Record<string, StockGroup[]>,
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [raw]);
  const shown = groups[active] ?? [];
  const rows = shown.reduce((sum, g) => sum + g.lines.length, 0);
  const boxes = shown.reduce((sum, g) => sum + g.boxes, 0);

  const onExport = async () => {
    if (!token) return;
    setExporting(true);
    try {
      const { bytes, fileName } = await downloadReport(token, def.path, { ...baseQuery(), ...(active ? { status: active } : {}) });
      await saveAndShareXlsx(bytes, fileName);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Export failed.");
    } finally {
      setExporting(false);
    }
  };

  const warehouseLabel = warehouseId === 0 ? "All warehouses" : (warehouses.find((w) => w.id === warehouseId)?.code ?? "Warehouse");

  return (
    <Screen>
      <View style={styles.head}>
        {warehouses.length > 1 ? (
          <TouchableOpacity style={styles.picker} onPress={() => setWarehouseSheet(true)} activeOpacity={0.75}>
            <Text style={styles.pickerLabel}>Warehouse</Text>
            <Text style={styles.pickerValue}>{warehouseLabel}</Text>
            <AppIcon name="chevron-down" size={16} color={colors.textMuted} />
          </TouchableOpacity>
        ) : null}
        <SearchField containerStyle={styles.search} placeholder={def.searchPlaceholder ?? "Search"} value={search} onChangeText={setSearch} autoCorrect={false} />
        <View style={styles.totalsRow}>
          <Text style={styles.totalsText} numberOfLines={1}>
            <Text style={styles.totalsStrong}>{num(shown.length, 0)}</Text> materials · <Text style={styles.totalsStrong}>{num(rows, 0)}</Text> rows · <Text style={styles.totalsStrong}>{num(boxes, 0)}</Text> boxes
          </Text>
          {canExport ? (
            <TouchableOpacity style={styles.exportPill} onPress={onExport} disabled={exporting || loading || shown.length === 0} accessibilityRole="button" accessibilityLabel="Export to Excel">
              {exporting ? <ActivityIndicator size="small" color={colors.primary} /> : <AppIcon name="download-outline" size={18} color={colors.primary} />}
              <Text style={styles.exportText}>{exporting ? "Preparing" : "Excel"}</Text>
            </TouchableOpacity>
          ) : null}
        </View>
        {error ? (
          <View style={styles.error}>
            <Text style={styles.errorText}>{error}</Text>
            <TouchableOpacity onPress={() => void load("initial")}><Text style={styles.retry}>Try again</Text></TouchableOpacity>
          </View>
        ) : null}
      </View>

      <PivotPager
        tabs={statuses.map((s) => ({ value: s.key, label: s.label }))}
        onChange={(value) => setActive(value)}
        renderPage={(tab) => {
          const list = groups[tab.value] ?? [];
          return (
            <FlatList
              data={loading ? [] : list}
              keyExtractor={(g) => g.code}
              renderItem={({ item }) => <MaterialCard group={item} biggest={list[0]?.boxes ?? 1} />}
              refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void load("refresh")} tintColor={colors.primary} />}
              contentContainerStyle={styles.listContent}
              keyboardShouldPersistTaps="handled"
              showsVerticalScrollIndicator={false}
              ListEmptyComponent={loading ? <SkeletonList /> : error ? null : <EmptyState icon="document-text-outline" title="Nothing to show" subtitle="Try a different search." />}
            />
          );
        }}
      />

      <OptionListSheet
        visible={warehouseSheet}
        title="Warehouse"
        options={[{ value: 0, label: "All" }, ...warehouses.map((w) => ({ value: w.id, label: w.code }))]}
        onClose={() => setWarehouseSheet(false)}
        onSelect={(v) => { setWarehouseId(v); setWarehouseSheet(false); }}
      />
    </Screen>
  );
}

const styles = themed(() => ({
  flex: { flex: 1, minWidth: 0 },
  head: { paddingHorizontal: spacing.lg, paddingTop: spacing.md },
  picker: { flexDirection: "row", alignItems: "center", backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, paddingHorizontal: spacing.md, paddingVertical: spacing.md, marginBottom: spacing.sm },
  pickerLabel: { ...typography.label, color: colors.textSecondary, textTransform: "uppercase", marginRight: spacing.md },
  pickerValue: { ...typography.bodyStrong, color: colors.textPrimary, flex: 1 },
  search: { marginBottom: spacing.sm },
  totalsRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.md, marginBottom: spacing.xs },
  totalsText: { ...typography.caption, color: colors.textSecondary, flex: 1 },
  totalsStrong: { ...typography.bodyStrong, color: colors.textPrimary },
  exportPill: { flexDirection: "row", alignItems: "center", gap: 6, borderRadius: radius.pill, borderWidth: 1, borderColor: colors.primary, paddingVertical: 6, paddingHorizontal: spacing.md },
  exportText: { ...typography.label, color: colors.primaryLink },
  error: { backgroundColor: colors.dangerSoft, borderRadius: radius.lg, padding: spacing.md, marginVertical: spacing.sm },
  errorText: { ...typography.body, color: colors.dangerText },
  retry: { ...typography.bodyStrong, color: colors.dangerText, marginTop: spacing.xs, textDecorationLine: "underline" },
  listContent: { padding: spacing.lg, paddingBottom: spacing.xxxl },
  card: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, marginBottom: spacing.md, gap: spacing.sm },
  top: { flexDirection: "row", alignItems: "flex-start", gap: spacing.md },
  title: { ...typography.subtitle, color: colors.textPrimary },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  total: { alignItems: "flex-end" },
  totalText: { fontSize: 20, fontWeight: "800", color: colors.textPrimary },
  track: { height: 10, borderRadius: radius.pill, backgroundColor: colors.surfaceAlt, overflow: "hidden" },
  bar: { flexDirection: "row", height: 10, borderRadius: radius.pill, overflow: "hidden" },
  bottom: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  legend: { flex: 1, flexDirection: "row", flexWrap: "wrap", columnGap: spacing.md, rowGap: 2 },
  legendItem: { flexDirection: "row", alignItems: "center", gap: 5 },
  legendDot: { width: 8, height: 8, borderRadius: 4 },
  legendText: { ...typography.caption, color: colors.textSecondary },
  pkmList: { borderTopWidth: 1, borderTopColor: colors.border, paddingTop: spacing.sm, gap: spacing.sm },
  pkmRow: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  pkmLabel: { ...typography.label, color: colors.textPrimary, width: 76 },
  pkmBarWrap: { flex: 1, gap: 2 },
  pkmTrack: { height: 6, borderRadius: radius.pill, backgroundColor: colors.surfaceAlt, overflow: "hidden" },
  pkmFill: { height: 6, borderRadius: radius.pill, backgroundColor: colors.primary },
  pkmBoxes: { ...typography.bodyStrong, color: colors.textPrimary, minWidth: 48, textAlign: "right" },
}));
