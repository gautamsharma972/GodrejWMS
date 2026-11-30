import { useLocalSearchParams, useNavigation } from "expo-router";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ActivityIndicator, FlatList, RefreshControl, StyleSheet, Text, TextInput, TouchableOpacity, View } from "react-native";
import { downloadReport, getReport, getReportWarehouses, type ReportQuery } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { AppIcon } from "../../components/ui/AppIcon";
import { BottomSheet } from "../../components/ui/BottomSheet";
import { Button } from "../../components/ui/Button";
import { Card } from "../../components/ui/Card";
import { ChipRow } from "../../components/ui/ChipRow";
import { EmptyState } from "../../components/ui/EmptyState";
import { KpiTile } from "../../components/ui/KpiTile";
import { OptionListSheet } from "../../components/ui/OptionListSheet";
import { Screen } from "../../components/ui/Screen";
import { SearchField } from "../../components/ui/SearchField";
import { SkeletonList } from "../../components/ui/Skeleton";
import { StatusBadge } from "../../components/ui/StatusBadge";
import { colors, radius, spacing, typography } from "../../theme";
import type { WarehouseOption } from "../../types/api";
import { OPERATIONS_KINDS, findReport, type ReportCard, type ReportDef } from "../../reports/definitions";
import { saveAndShareXlsx } from "../../utils/saveAndShare";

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

      {summary.length > 0 ? (
        <View style={styles.kpis}>
          {summary.map((s) => (
            <KpiTile key={s.label} label={s.label} value={s.value} tone={s.tone} />
          ))}
        </View>
      ) : null}

      {canExport ? (
        <Button
          title={exporting ? "Preparing file..." : "Export to Excel"}
          variant="outline"
          onPress={onExport}
          loading={exporting}
          disabled={exporting || isLoading || cards.length === 0}
          icon={<AppIcon name="download-outline" size={18} color={colors.primary} />}
          style={styles.export}
        />
      ) : null}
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
          data={isLoading ? [] : cards}
          keyExtractor={(item) => item.key}
          ListHeaderComponent={header}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={() => load("refresh")} tintColor={colors.primary} />}
          contentContainerStyle={{ paddingBottom: 32 }}
          onEndReachedThreshold={0.4}
          onEndReached={() => {
            if (def.paged && !isLoadingMore && page < totalPages) load("more");
          }}
          ListFooterComponent={isLoadingMore ? <ActivityIndicator color={colors.primary} style={{ margin: spacing.lg }} /> : null}
          renderItem={({ item }) => (
            <Card style={styles.card}>
              <View style={styles.cardHead}>
                <View style={styles.cardTitleWrap}>
                  <Text style={styles.cardTitle}>{item.title}</Text>
                  {item.subtitle ? <Text style={styles.cardSubtitle}>{item.subtitle}</Text> : null}
                </View>
                {item.badge ? <StatusBadge label={item.badge.label} tone={item.badge.tone} /> : null}
              </View>
              <View style={styles.fields}>
                {item.fields.map((f) => (
                  <View key={f.label} style={styles.field}>
                    <Text style={styles.fieldLabel}>{f.label}</Text>
                    <Text style={styles.fieldValue}>{f.value}</Text>
                  </View>
                ))}
              </View>
            </Card>
          )}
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

const styles = StyleSheet.create({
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
  kindRow: { paddingVertical: spacing.md, borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: colors.border },
  kindText: { ...typography.body, color: colors.textPrimary },
});
