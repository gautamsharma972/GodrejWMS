import { useLocalSearchParams, useNavigation } from "expo-router";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ActivityIndicator, FlatList, RefreshControl, StyleSheet, Text, TextInput, TouchableOpacity, View } from "react-native";
import { downloadReport, getReport, getReportWarehouses, type ReportQuery } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { AppIcon } from "../../components/ui/AppIcon";
import { BottomSheet } from "../../components/ui/BottomSheet";
import { ChipRow } from "../../components/ui/ChipRow";
import { EmptyState } from "../../components/ui/EmptyState";
import { OptionListSheet } from "../../components/ui/OptionListSheet";
import { Screen } from "../../components/ui/Screen";
import { SearchField } from "../../components/ui/SearchField";
import { SkeletonList } from "../../components/ui/Skeleton";
import { StatusBadge } from "../../components/ui/StatusBadge";
import { colors, radius, shadow, spacing, typography, themed, lazyTheme } from "../../theme";
import type { WarehouseOption } from "../../types/api";
import { OPERATIONS_KINDS, findReport, type ReportCard, type ReportDef, type ReportField } from "../../reports/definitions";
import { saveAndShareXlsx } from "../../utils/saveAndShare";
import { MaterialStockView } from "../../components/reports/MaterialStockView";
import { PendingConfirmationView } from "../../components/reports/PendingConfirmationView";

const DATE_PRESETS = [
  { key: "today", label: "Today" },
  { key: "7d", label: "7 days" },
  { key: "30d", label: "30 days" },
  { key: "month", label: "This month" },
  { key: "all", label: "All time" },
];

const OVERDUE_CHIPS = [
  { key: "12", label: "12 h" },
  { key: "24", label: "24 h" },
  { key: "48", label: "48 h" },
  { key: "72", label: "72 h" },
];

/** [from, to] as ISO strings for a preset, in the device's own day boundaries. "all" sends nothing. */
function rangeFor(preset: string): { fromDate?: string; toDate?: string } {
  const now = new Date();
  const startOfDay = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const endOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 23, 59, 59, 999);
  switch (preset) {
    case "today":
      return { fromDate: startOfDay(now).toISOString(), toDate: endOfToday.toISOString() };
    case "7d":
      return { fromDate: startOfDay(new Date(now.getTime() - 6 * 86_400_000)).toISOString(), toDate: endOfToday.toISOString() };
    case "30d":
      return { fromDate: startOfDay(new Date(now.getTime() - 29 * 86_400_000)).toISOString(), toDate: endOfToday.toISOString() };
    case "month":
      return { fromDate: new Date(now.getFullYear(), now.getMonth(), 1).toISOString(), toDate: endOfToday.toISOString() };
    default:
      return {};
  }
}

const PAGE_SIZE = 50;

export default function ReportScreen() {
  const { key, kind, preset } = useLocalSearchParams<{ key: string; kind?: string; preset?: string }>();
  const def = findReport(key);
  if (!def) {
    return (
      <Screen padded>
        <EmptyState icon="alert-circle-outline" title="Report not found" />
      </Screen>
    );
  }
  // Reports with their own layout.
  if (def.key === "material-stock") return <MaterialStockView def={def} />;
  if (def.key === "pending-confirmation") return <PendingConfirmationView def={def} />;
  return <ReportBody def={def} initialKind={kind} initialPreset={preset} />;
}

function ReportBody({ def, initialKind, initialPreset }: { def: ReportDef; initialKind?: string; initialPreset?: string }) {
  const { token, permissions } = useAuth();
  const navigation = useNavigation();
  const canExport = def.exportable && permissions.includes("Reports.Export");

  useLayoutEffect(() => {
    navigation.setOptions({ title: def.title });
  }, [navigation, def.title]);

  const has = (f: string) => (def.filters as string[]).includes(f);

  const [preset, setPreset] = useState(DATE_PRESETS.some((p) => p.key === initialPreset) ? (initialPreset as string) : "7d");
  const [warehouses, setWarehouses] = useState<WarehouseOption[]>([]);
  const [warehouseId, setWarehouseId] = useState(0);
  const [warehouseSheet, setWarehouseSheet] = useState(false);
  const [kind, setKind] = useState(OPERATIONS_KINDS.some((k) => k.key === initialKind) ? (initialKind as string) : OPERATIONS_KINDS[0].key);
  const [kindSheet, setKindSheet] = useState(false);
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("");
  const [overdue, setOverdue] = useState("24");
  const [criteria, setCriteria] = useState<Record<string, string>>({});
  const [includeConfirmed, setIncludeConfirmed] = useState(false);

  const [cards, setCards] = useState<ReportCard[]>([]);
  // The status chip chosen, remembered with the filters it was chosen under so it clears itself when they change.
  const [badgeChoice, setBadgeChoice] = useState({ filters: "", label: "" });
  const [summary, setSummary] = useState<ReturnType<NonNullable<ReportDef["toSummary"]>>>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [isLoadingMore, setIsLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [exporting, setExporting] = useState(false);
  const [page, setPage] = useState(1);
  const [totalPages, setTotalPages] = useState(1);

  // A late response from an older filter must not overwrite a newer one.
  const requestId = useRef(0);

  useEffect(() => {
    if (!token || !has("warehouse")) return;
    getReportWarehouses(token).then(setWarehouses).catch(() => setWarehouses([]));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [token]);

  const hasCriteria = useMemo(
    () => (def.criteria ?? []).some((c) => (criteria[c.key] ?? "").trim() !== ""),
    [def.criteria, criteria],
  );

  const buildQuery = useCallback((): ReportQuery => {
    const q: ReportQuery = {};
    if (has("dateRange")) Object.assign(q, rangeFor(preset));
    if (has("warehouse") && warehouseId > 0) q.warehouseId = warehouseId;
    if (has("kind")) q.kind = kind;
    if (has("search") && search.trim()) q.search = search.trim();
    if (has("status") && status) q.status = status;
    if (has("overdue")) q.overdueHours = Number(overdue);
    if (has("criteria")) {
      for (const c of def.criteria ?? []) {
        const v = (criteria[c.key] ?? "").trim();
        if (v) q[c.key] = v;
      }
      if (includeConfirmed) q.includeConfirmed = true;
    }
    return q;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [preset, warehouseId, kind, search, status, overdue, criteria, includeConfirmed, def]);

  const load = useCallback(
    async (mode: "initial" | "refresh" | "more") => {
      if (!token) return;
      if (has("criteria") && !hasCriteria) {
        setCards([]);
        setSummary([]);
        setIsLoading(false);
        return;
      }

      const id = ++requestId.current;
      const nextPage = mode === "more" ? page + 1 : 1;
      if (mode === "initial") setIsLoading(true);
      if (mode === "refresh") setIsRefreshing(true);
      if (mode === "more") setIsLoadingMore(true);
      setError(null);

      try {
        const query = buildQuery();
        if (def.paged) {
          query.page = nextPage;
          query.pageSize = PAGE_SIZE;
        }
        const data = await getReport<unknown>(token, def.path, query);
        if (id !== requestId.current) return;

        const next = def.toCards(data);
        setCards((prev) => (mode === "more" ? [...prev, ...next] : next));
        setSummary(def.toSummary ? def.toSummary(data) : []);
        if (def.paged) {
          const d = data as { pageNumber?: number; totalPages?: number };
          setPage(d.pageNumber ?? nextPage);
          setTotalPages(d.totalPages ?? 1);
        }
      } catch (e) {
        if (id !== requestId.current) return;
        setError(e instanceof Error ? e.message : "Could not load this report.");
      } finally {
        if (id === requestId.current) {
          setIsLoading(false);
          setIsRefreshing(false);
          setIsLoadingMore(false);
        }
      }
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [token, def, buildQuery, hasCriteria, page],
  );

  // Reload when a filter changes; typed text is debounced so each keystroke is not a request.
  const filterKey = JSON.stringify(buildQuery());
  const activeBadge = badgeChoice.filters === filterKey ? badgeChoice.label : "";
  // Status chips (Partial / Failed, High / Medium ...) with counts, for reports that load everything at once; a paged report would count only what is loaded.
  const badgeChips = useMemo(() => {
    if (def.paged) return [];
    const counts = new Map<string, number>();
    for (const c of cards) if (c.badge) counts.set(c.badge.label, (counts.get(c.badge.label) ?? 0) + 1);
    return counts.size >= 2 ? [{ key: "", label: `All ${cards.length}` }, ...[...counts].map(([label, count]) => ({ key: label, label: `${label} ${count}` }))] : [];
  }, [cards, def.paged]);
  const visibleCards = activeBadge ? cards.filter((c) => c.badge?.label === activeBadge) : cards;
  useEffect(() => {
    const timer = setTimeout(() => load("initial"), has("search") || has("criteria") ? 350 : 0);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [filterKey, token]);

  const onExport = async () => {
    if (!token) return;
    setExporting(true);
    try {
      const { bytes, fileName } = await downloadReport(token, def.path, buildQuery());
      await saveAndShareXlsx(bytes, fileName);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Export failed.");
    } finally {
      setExporting(false);
    }
  };

  const warehouseLabel = warehouseId === 0 ? "All warehouses" : (warehouses.find((w) => w.id === warehouseId)?.code ?? "Warehouse");
  const kindLabel = OPERATIONS_KINDS.find((k) => k.key === kind)?.label ?? kind;

  const header = (
    <View>
      {has("kind") ? (
        <TouchableOpacity style={styles.picker} onPress={() => setKindSheet(true)} activeOpacity={0.75}>
          <Text style={styles.pickerLabel}>Report</Text>
          <Text style={styles.pickerValue}>{kindLabel}</Text>
          <AppIcon name="chevron-down" size={16} color={colors.textMuted} />
        </TouchableOpacity>
      ) : null}
      {has("warehouse") && warehouses.length > 1 ? (
        <TouchableOpacity style={styles.picker} onPress={() => setWarehouseSheet(true)} activeOpacity={0.75}>
          <Text style={styles.pickerLabel}>Warehouse</Text>
          <Text style={styles.pickerValue}>{warehouseLabel}</Text>
          <AppIcon name="chevron-down" size={16} color={colors.textMuted} />
        </TouchableOpacity>
      ) : null}
      {has("dateRange") ? <ChipRow chips={DATE_PRESETS} selectedKey={preset} onSelect={setPreset} /> : null}
      {has("overdue") ? (
        <View>
          <Text style={styles.hint}>Overdue after</Text>
          <ChipRow chips={OVERDUE_CHIPS} selectedKey={overdue} onSelect={setOverdue} />
        </View>
      ) : null}
      {has("status") && def.statusOptions ? (
        <ChipRow chips={def.statusOptions} selectedKey={status} onSelect={setStatus} />
      ) : null}
      {has("search") ? (
        <SearchField
          containerStyle={styles.search}
          placeholder={def.searchPlaceholder ?? "Search"}
          value={search}
          onChangeText={setSearch}
          autoCorrect={false}
        />
      ) : null}
      {has("criteria")
        ? (
          <View>
            {(def.criteria ?? []).map((c) => (
              <TextInput
                key={c.key}
                style={styles.input}
                placeholder={c.label}
                placeholderTextColor={colors.textMuted}
                keyboardType={c.numeric ? "number-pad" : "default"}
                autoCapitalize={c.numeric ? "none" : "characters"}
                autoCorrect={false}
                value={criteria[c.key] ?? ""}
                onChangeText={(v) => setCriteria((prev) => ({ ...prev, [c.key]: v }))}
              />
            ))}
            <ChipRow
              chips={[{ key: "no", label: "Open only" }, { key: "yes", label: "Include confirmed" }]}
              selectedKey={includeConfirmed ? "yes" : "no"}
              onSelect={(k) => setIncludeConfirmed(k === "yes")}
            />
          </View>
        )
        : null}

      <SummaryStrip items={summary} />
      <View style={styles.toolbar}>
        <Text style={styles.toolbarText}>{isLoading ? "Loading" : `${visibleCards.length.toLocaleString("en-IN")} ${visibleCards.length === 1 ? "result" : "results"}${def.paged && page < totalPages ? " so far" : ""}`}</Text>
        {canExport ? (
          <TouchableOpacity style={styles.exportPill} onPress={onExport} disabled={exporting || isLoading || cards.length === 0} accessibilityRole="button" accessibilityLabel="Export to Excel">
            {exporting ? <ActivityIndicator size="small" color={colors.primary} /> : <AppIcon name="download-outline" size={18} color={colors.primary} />}
            <Text style={styles.exportText}>{exporting ? "Preparing" : "Excel"}</Text>
          </TouchableOpacity>
        ) : null}
      </View>
      {badgeChips.length > 0 ? <ChipRow chips={badgeChips} selectedKey={activeBadge} onSelect={(label) => setBadgeChoice({ filters: filterKey, label })} /> : null}
      {error ? (
        <View style={styles.error}>
          <Text style={styles.errorText}>{error}</Text>
          <TouchableOpacity onPress={() => load("initial")}>
            <Text style={styles.retry}>Try again</Text>
          </TouchableOpacity>
        </View>
      ) : null}
    </View>
  );

  return (
    <Screen padded>
      {/* One list for loading and loaded states: swapping it for a skeleton view unmounted the search box mid-typing and
          dropped the keyboard on every debounced reload. */}
        <FlatList
          data={isLoading ? [] : visibleCards}
          keyExtractor={(item) => item.key}
          ListHeaderComponent={header}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={() => load("refresh")} tintColor={colors.primary} />}
          contentContainerStyle={{ paddingBottom: 32 }}
          onEndReachedThreshold={0.4}
          onEndReached={() => {
            if (def.paged && !isLoadingMore && page < totalPages) load("more");
          }}
          ListFooterComponent={isLoadingMore ? <ActivityIndicator color={colors.primary} style={{ margin: spacing.lg }} /> : null}
          renderItem={({ item }) => <ReportCardView card={item} />}
          keyboardShouldPersistTaps="handled"
          ListEmptyComponent={
            isLoading ? (
              <SkeletonList />
            ) : error ? null : (
              <EmptyState
                icon="document-text-outline"
                title={has("criteria") && !hasCriteria ? "Enter something to look up" : "Nothing to show"}
                subtitle={
                  has("criteria") && !hasCriteria
                    ? "Fill in at least one of the fields above."
                    : "Try a wider date range or different filters."
                }
              />
            )
          }
        />

      <OptionListSheet
        visible={warehouseSheet}
        title="Warehouse"
        options={[{ value: 0, label: "All" }, ...warehouses.map((w) => ({ value: w.id, label: w.code }))]}
        onClose={() => setWarehouseSheet(false)}
        onSelect={(v) => {
          setWarehouseId(v);
          setWarehouseSheet(false);
        }}
      />
      <KindSheet
        visible={kindSheet}
        onClose={() => setKindSheet(false)}
        onSelect={(k) => {
          setKind(k);
          setKindSheet(false);
        }}
      />
    </Screen>
  );
}


const TONE_COLOR = lazyTheme((): Record<string, string> => ({
  success: colors.success, warning: colors.warning, danger: colors.danger, info: colors.info, neutral: colors.neutralSolid, primary: colors.primary,
}));

const DATE_LABEL = /^(created|since|date|last|updated|completed|received|uploaded|posted|confirmed)/i;
const DATE_VALUE = /^\d{1,2} [A-Z][a-z]{2} \d{4}/;
const WARN_LABEL = /shortfall|short|variance|difference|issue|failed|missing/i;
const isDateField = (f: ReportField) => DATE_LABEL.test(f.label) || DATE_VALUE.test(f.value);
const isZero = (value: string) => value === "0" || value === "0.00" || value === "-";
const CODE_LABEL = /material|sku|code|^id$|reference|batch|pkm|aop|design|zone|rack|location|warehouse|user|status|type|reason|kind/i;
/** A quantity (9, 2,18,784, ₹10, 12.5%) as opposed to a code or name (40050629, OCT|2026, HIT RAT SPRAY). */
const isQuantity = (f: ReportField) => !CODE_LABEL.test(f.label) && /^[₹-]?[\d,.]+%?$/.test(f.value) && f.value.replace(/[^\d]/g, "").length < 7;

/** The headline numbers of a report on one slim card: each figure over its label, separated by hairlines. */
function SummaryStrip({ items }: { items: NonNullable<ReturnType<NonNullable<ReportDef["toSummary"]>>> }) {
  if (items.length === 0) return null;
  return (
    <View style={styles.strip}>
      {items.map((item, i) => (
        <View key={item.label} style={[styles.stripItem, i > 0 && styles.stripDivider, items.length > 3 && { width: "50%" }]}>
          <Text style={[styles.stripValue, { color: item.tone === "danger" ? colors.dangerText : item.tone === "success" ? colors.successText : colors.textPrimary }]} numberOfLines={1} adjustsFontSizeToFit>{item.value}</Text>
          <Text style={styles.stripLabel} numberOfLines={2}>{item.label}</Text>
        </View>
      ))}
    </View>
  );
}

/** One report row as a calm card: title and status first, the key figures in a grid, long remarks set apart in a tinted box, dates in a quiet footer. */
function ReportCardView({ card }: { card: ReportCard }) {
  const accent = card.badge ? TONE_COLOR[card.badge.tone] ?? colors.border : undefined;
  const notes = card.fields.filter((f) => f.value.length > 30 && !isDateField(f));
  const dates = card.fields.filter(isDateField);
  const rest = card.fields.filter((f) => !notes.includes(f) && !dates.includes(f));
  // Quantities get big type; codes and names (material, PKM, AOP, design ...) become small tags so they do not shout like numbers.
  const metrics = rest.filter(isQuantity);
  const tags = rest.filter((f) => !isQuantity(f));
  const columns = metrics.length >= 3 ? 3 : Math.max(1, metrics.length);
  return (
    <View style={styles.reportCard}>
      {accent ? <View style={[styles.accent, { backgroundColor: accent }]} /> : null}
      <View style={styles.cardHead}>
        <View style={styles.cardTitleWrap}>
          <Text style={styles.cardTitle} numberOfLines={2}>{card.title}</Text>
          {card.subtitle ? <Text style={styles.cardSubtitle} numberOfLines={2}>{card.subtitle}</Text> : null}
        </View>
        {card.badge ? <StatusBadge label={card.badge.label} tone={card.badge.tone} /> : null}
      </View>
      {tags.length > 3 ? (
        <View style={styles.detailGrid}>
          {tags.map((f) => (
            <View key={f.label} style={styles.detailItem}>
              <Text style={styles.tagLabel}>{f.label}</Text>
              <Text style={styles.detailValue} numberOfLines={1} adjustsFontSizeToFit>{f.value}</Text>
            </View>
          ))}
        </View>
      ) : tags.length > 0 ? (
        <View style={styles.tagRow}>
          {tags.map((f) => (
            <View key={f.label} style={styles.tag}>
              <Text style={styles.tagLabel}>{f.label}</Text>
              <Text style={styles.tagValue} numberOfLines={1}>{f.value}</Text>
            </View>
          ))}
        </View>
      ) : null}
      {metrics.length > 0 ? (
        <View style={styles.metricGrid}>
          {metrics.map((f) => (
            <View key={f.label} style={{ width: `${100 / columns}%` }}>
              <Text style={[styles.metricValue, isZero(f.value) && styles.metricZero, !isZero(f.value) && WARN_LABEL.test(f.label) && styles.metricWarn]} numberOfLines={1} adjustsFontSizeToFit>{f.value}</Text>
              <Text style={styles.metricLabel} numberOfLines={1}>{f.label}</Text>
            </View>
          ))}
        </View>
      ) : null}
      {notes.map((f) => (
        <View key={f.label} style={styles.note}>
          <Text style={styles.noteLabel}>{f.label}</Text>
          <Text style={styles.noteText}>{f.value}</Text>
        </View>
      ))}
      {dates.length > 0 ? (
        <View style={styles.dateRow}>
          <AppIcon name="time-outline" size={14} color={colors.textMuted} />
          <Text style={styles.dateText} numberOfLines={2}>{dates.map((f) => `${f.label} ${f.value}`).join("  ·  ")}</Text>
        </View>
      ) : null}
    </View>
  );
}

/** The operations report has 22 kinds; they are names, so a one-column list reads better than the three-column chip grid. */
function KindSheet({ visible, onClose, onSelect }: { visible: boolean; onClose: () => void; onSelect: (key: string) => void }) {
  return (
    <BottomSheet visible={visible} title="Operations report" onClose={onClose} maxHeightPercent={70}>
      <FlatList
        data={OPERATIONS_KINDS}
        keyExtractor={(k) => k.key}
        renderItem={({ item }) => (
          <TouchableOpacity style={styles.kindRow} onPress={() => onSelect(item.key)}>
            <Text style={styles.kindText}>{item.label}</Text>
          </TouchableOpacity>
        )}
      />
    </BottomSheet>
  );
}

const styles = themed(() => ({
  picker: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.surface,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: spacing.md,
    paddingVertical: spacing.md,
    marginBottom: spacing.sm,
  },
  pickerLabel: { ...typography.label, color: colors.textSecondary, textTransform: "uppercase", marginRight: spacing.md },
  pickerValue: { ...typography.bodyStrong, color: colors.textPrimary, flex: 1 },
  hint: { ...typography.caption, color: colors.textSecondary, marginTop: spacing.xs },
  search: { marginTop: spacing.sm, marginBottom: spacing.sm },
  input: {
    backgroundColor: colors.surface,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: spacing.md,
    paddingVertical: spacing.md,
    marginBottom: spacing.sm,
    color: colors.textPrimary,
    fontSize: 15,
  },
  kpis: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm, marginVertical: spacing.md },
  export: { marginBottom: spacing.md },
  error: { backgroundColor: colors.dangerSoft, borderRadius: radius.lg, padding: spacing.md, marginVertical: spacing.md },
  errorText: { ...typography.body, color: colors.dangerText },
  retry: { ...typography.bodyStrong, color: colors.dangerText, marginTop: spacing.xs, textDecorationLine: "underline" },
  card: { marginBottom: spacing.md },
  cardHead: { flexDirection: "row", justifyContent: "space-between", alignItems: "flex-start", gap: spacing.sm },
  cardTitleWrap: { flex: 1 },
  cardTitle: { ...typography.subtitle, color: colors.textPrimary },
  cardSubtitle: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  fields: { flexDirection: "row", flexWrap: "wrap", marginTop: spacing.sm, gap: spacing.sm },
  field: { minWidth: "30%", flexGrow: 1 },
  fieldLabel: { ...typography.caption, color: colors.textMuted },
  fieldValue: { ...typography.bodyStrong, color: colors.textPrimary },
  strip: { flexDirection: "row", flexWrap: "wrap", backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, paddingVertical: spacing.md, marginTop: spacing.md, ...shadow.card },
  stripItem: { flex: 1, minWidth: 0, paddingHorizontal: spacing.md },
  stripDivider: { borderLeftWidth: 1, borderLeftColor: colors.border },
  stripValue: { fontSize: 22, fontWeight: "800" },
  stripLabel: { ...typography.caption, color: colors.textSecondary, marginTop: 1 },
  toolbar: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginTop: spacing.md, marginBottom: spacing.xs },
  toolbarText: { ...typography.caption, color: colors.textSecondary },
  exportPill: { flexDirection: "row", alignItems: "center", gap: 6, borderRadius: radius.pill, borderWidth: 1, borderColor: colors.primary, paddingVertical: 6, paddingHorizontal: spacing.md },
  exportText: { ...typography.label, color: colors.primaryLink },
  reportCard: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, marginBottom: spacing.md, gap: spacing.md, overflow: "hidden", ...shadow.card },
  accent: { position: "absolute", left: 0, top: 0, bottom: 0, width: 4 },
  detailGrid: { flexDirection: "row", flexWrap: "wrap", rowGap: spacing.sm },
  detailItem: { width: "33.3%", paddingRight: spacing.sm },
  detailValue: { ...typography.label, fontSize: 13, color: colors.textPrimary },
  tagRow: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  tag: { flexDirection: "row", alignItems: "center", gap: 6, backgroundColor: colors.surfaceAlt, borderRadius: radius.pill, paddingVertical: 4, paddingHorizontal: spacing.md, maxWidth: "100%" },
  tagLabel: { ...typography.caption, color: colors.textMuted },
  tagValue: { ...typography.label, color: colors.textPrimary, flexShrink: 1 },
  metricGrid: { flexDirection: "row", flexWrap: "wrap", rowGap: spacing.md },
  metricValue: { fontSize: 17, fontWeight: "800", color: colors.textPrimary },
  metricZero: { color: colors.textMuted, fontWeight: "600" },
  metricWarn: { color: colors.dangerText },
  metricLabel: { ...typography.caption, color: colors.textSecondary, marginTop: 1 },
  note: { backgroundColor: colors.surfaceAlt, borderRadius: radius.md, padding: spacing.md, gap: 2 },
  noteLabel: { ...typography.label, color: colors.textMuted, textTransform: "uppercase", letterSpacing: 0.4 },
  noteText: { ...typography.body, color: colors.textPrimary },
  dateRow: { flexDirection: "row", alignItems: "center", gap: 6 },
  dateText: { ...typography.caption, color: colors.textMuted, flex: 1 },
  kindRow: { paddingVertical: spacing.md, borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: colors.border },
  kindText: { ...typography.body, color: colors.textPrimary },
}));
