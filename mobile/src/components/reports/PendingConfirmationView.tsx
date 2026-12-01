import { LinearGradient } from "expo-linear-gradient";
import { useNavigation } from "expo-router";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ActivityIndicator, FlatList, RefreshControl, Text, TouchableOpacity, View } from "react-native";
import { downloadReport, getReport, getReportWarehouses } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { colors, gradients, radius, shadow, spacing, typography, themed } from "../../theme";
import type { WarehouseOption } from "../../types/api";
import { num, type ReportDef } from "../../reports/definitions";
import { saveAndShareXlsx } from "../../utils/saveAndShare";
import { formatDateTime } from "../../utils/status";
import { AppIcon } from "../ui/AppIcon";
import { EmptyState } from "../ui/EmptyState";
import { OptionListSheet } from "../ui/OptionListSheet";
import { PivotPager } from "../ui/PivotPager";
import { Screen } from "../ui/Screen";
import { SkeletonList } from "../ui/Skeleton";
import { StatusBadge } from "../ui/StatusBadge";

interface PendingRow {
  key: string;
  kind: string;
  reference: string;
  warehouse: string;
  since: string;
  ageHours: number;
  waitingBoxes: number;
  awaitingConfirm: number;
  pickReserved: number;
  overdue: boolean;
  status: string;
}

interface PendingData { overdueCount: number; waitingInwardBoxes: number; waitingPulloutBoxes: number; rows: PendingRow[] }

const OVERDUE_HOURS = [12, 24, 48, 72];

/** The server names the two kinds "GRN" and "Pullout". */
const isInward = (kind: string) => /grn|inward/i.test(kind);

const numberOf = (value: unknown) => (Number.isFinite(Number(value)) ? Number(value) : 0);
const textOf = (value: unknown) => (value === null || value === undefined ? "" : String(value));

function read(data: unknown): PendingData {
  const d = (data && typeof data === "object" ? data : {}) as Record<string, unknown>;
  const rows = (Array.isArray(d.rows) ? (d.rows as Record<string, unknown>[]) : []).map((r) => ({
    key: `${textOf(r.kind)}-${textOf(r.id)}`,
    kind: textOf(r.kind),
    reference: textOf(r.referenceNumber),
    warehouse: textOf(r.warehouseCode),
    since: r.since ? formatDateTime(String(r.since)) : "",
    ageHours: numberOf(r.ageHours),
    waitingBoxes: numberOf(r.waitingBoxes),
    awaitingConfirm: numberOf(r.awaitingConfirmCount),
    pickReserved: numberOf(r.pickReservedBoxes),
    overdue: Boolean(r.isOverdue),
    status: textOf(r.status),
  }));
  return { overdueCount: numberOf(d.overdueCount), waitingInwardBoxes: numberOf(d.waitingInwardBoxes), waitingPulloutBoxes: numberOf(d.waitingPulloutBoxes), rows };
}

/** 364.9 -> "15d 4h", 3.5 -> "3h 30m". */
function age(hours: number): string {
  if (hours >= 24) return `${Math.floor(hours / 24)}d ${Math.round(hours % 24)}h`;
  if (hours >= 1) return `${Math.floor(hours)}h ${Math.round((hours % 1) * 60)}m`;
  return `${Math.max(1, Math.round(hours * 60))}m`;
}

function Metric({ label, value }: { label: string; value: number }) {
  return (
    <View style={styles.metric}>
      <Text style={[styles.metricValue, value === 0 && styles.metricZero]}>{num(value, value % 1 === 0 ? 0 : 2)}</Text>
      <Text style={styles.metricLabel} numberOfLines={2}>{label}</Text>
    </View>
  );
}

/** One waiting GRN or pick-list: what it is and how long it has waited up front (the bar compares it with the oldest), the numbers underneath. */
function PendingCard({ row, oldest }: { row: PendingRow; oldest: number }) {
  const inward = isInward(row.kind);
  const tone = row.overdue ? colors.danger : colors.warning;
  return (
    <View style={[styles.card, row.overdue && styles.cardOverdue]}>
      <View style={styles.cardTop}>
        <View style={[styles.kindChip, { backgroundColor: inward ? colors.primarySoft : colors.infoSoft }]}>
          <AppIcon name={inward ? "download-outline" : "share-outline"} size={18} color={inward ? colors.primary : colors.info} />
        </View>
        <View style={styles.flex}>
          <Text style={styles.reference} numberOfLines={1}>{row.reference}</Text>
          <Text style={styles.meta} numberOfLines={1}>{row.kind}{row.warehouse ? ` · ${row.warehouse}` : ""}</Text>
        </View>
        {row.overdue ? <StatusBadge label="Overdue" tone="danger" /> : <StatusBadge label={row.status || "Waiting"} tone="warning" variant="soft" />}
      </View>
      <View style={styles.ageRow}>
        <Text style={[styles.age, { color: row.overdue ? colors.dangerText : colors.textPrimary }]}>{age(row.ageHours)}</Text>
        <View style={styles.flex}>
          <View style={styles.track}><View style={[styles.fill, { width: `${Math.max(3, (row.ageHours / Math.max(1, oldest)) * 100)}%`, backgroundColor: tone }]} /></View>
          <Text style={styles.meta}>Since {row.since}</Text>
        </View>
      </View>
      <View style={styles.metrics}>
        <Metric label="Waiting boxes" value={row.waitingBoxes} />
        <Metric label="Awaiting confirm" value={row.awaitingConfirm} />
        <Metric label="Pick reserved" value={row.pickReserved} />
      </View>
    </View>
  );
}

/** Pending confirmation: the totals and the overdue limit up top, then swipe between All / Overdue / Inward / Pullout. */
export function PendingConfirmationView({ def }: { def: ReportDef }) {
  const { token, permissions } = useAuth();
  const navigation = useNavigation();
  useLayoutEffect(() => {
    navigation.setOptions({ title: def.title });
  }, [navigation, def.title]);
  const canExport = permissions.includes("Reports.Export");
  const [warehouses, setWarehouses] = useState<WarehouseOption[]>([]);
  const [warehouseId, setWarehouseId] = useState(0);
  const [warehouseSheet, setWarehouseSheet] = useState(false);
  const [overdueHours, setOverdueHours] = useState(24);
  const [data, setData] = useState<PendingData | null>(null);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [exporting, setExporting] = useState(false);
  const request = useRef(0);

  useEffect(() => {
    if (!token) return;
    getReportWarehouses(token).then(setWarehouses).catch(() => setWarehouses([]));
  }, [token]);

  const query = useCallback(() => ({ overdueHours, ...(warehouseId > 0 ? { warehouseId } : {}) }), [overdueHours, warehouseId]);

  const load = useCallback(async (mode: "initial" | "refresh") => {
    if (!token) return;
    const id = ++request.current;
    if (mode === "initial") setLoading(true); else setRefreshing(true);
    setError(null);
    try {
      const result = read(await getReport<unknown>(token, def.path, query()));
      if (id === request.current) setData(result);
    } catch (e) {
      if (id === request.current) setError(e instanceof Error ? e.message : "Could not load this report.");
    } finally {
      if (id === request.current) { setLoading(false); setRefreshing(false); }
    }
  }, [token, def.path, query]);

  // Reload when the warehouse or the overdue limit changes.
  useEffect(() => {
    const timer = setTimeout(() => void load("initial"), 0);
    return () => clearTimeout(timer);
  }, [load]);

  const rows = useMemo(() => data?.rows ?? [], [data]);
  const oldest = Math.max(1, ...rows.map((r) => r.ageHours));
  const pages = [
    { value: "all", label: "All", rows },
    { value: "overdue", label: "Overdue", rows: rows.filter((r) => r.overdue) },
    { value: "inward", label: "Inward", rows: rows.filter((r) => isInward(r.kind)) },
    { value: "pullout", label: "Pullout", rows: rows.filter((r) => !isInward(r.kind)) },
  ];

  const onExport = async () => {
    if (!token) return;
    setExporting(true);
    try {
      const { bytes, fileName } = await downloadReport(token, def.path, query());
      await saveAndShareXlsx(bytes, fileName);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Export failed.");
    } finally {
      setExporting(false);
    }
  };

  const warehouseLabel = warehouseId === 0 ? "All warehouses" : (warehouses.find((w) => w.id === warehouseId)?.code ?? "Warehouse");
  const overdueCount = data?.overdueCount ?? 0;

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

        <View style={styles.heroShadow}>
          <LinearGradient colors={[...gradients.hero]} start={{ x: 0, y: 0 }} end={{ x: 1, y: 1 }} style={styles.hero}>
            <View style={styles.heroLeft}>
              <Text style={styles.heroKicker}>OVERDUE</Text>
              <Text style={[styles.heroValue, { color: data && overdueCount === 0 ? "#6ee7b7" : "#fca5a5" }]}>{data ? num(overdueCount, 0) : "-"}</Text>
              <Text style={styles.heroSub}>of {num(rows.length, 0)} waiting · over {overdueHours} h</Text>
            </View>
            <View style={styles.heroRight}>
              <View>
                <Text style={styles.heroStat}>{num(data?.waitingInwardBoxes ?? 0, 0)}</Text>
                <Text style={styles.heroSub}>Inward boxes waiting</Text>
              </View>
              <View>
                <Text style={styles.heroStat}>{num(data?.waitingPulloutBoxes ?? 0, 0)}</Text>
                <Text style={styles.heroSub}>Pullout boxes waiting</Text>
              </View>
            </View>
          </LinearGradient>
        </View>

        <View style={styles.controls}>
          <Text style={styles.controlLabel}>Overdue after</Text>
          <View style={styles.segmented}>
            {OVERDUE_HOURS.map((h) => {
              const on = h === overdueHours;
              return (
                <TouchableOpacity key={h} style={[styles.segment, on && styles.segmentOn]} onPress={() => setOverdueHours(h)} accessibilityRole="button" accessibilityState={{ selected: on }}>
                  <Text style={[styles.segmentText, on && styles.segmentTextOn]}>{h} h</Text>
                </TouchableOpacity>
              );
            })}
          </View>
          {canExport ? (
            <TouchableOpacity style={styles.exportPill} onPress={onExport} disabled={exporting || loading || rows.length === 0} accessibilityRole="button" accessibilityLabel="Export to Excel">
              {exporting ? <ActivityIndicator size="small" color={colors.primary} /> : <AppIcon name="download-outline" size={18} color={colors.primary} />}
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
        tabs={pages.map((p) => ({ value: p.value, label: p.label, count: data ? p.rows.length : undefined }))}
        renderPage={(tab) => {
          const list = pages.find((p) => p.value === tab.value)?.rows ?? [];
          return (
            <FlatList
              data={loading ? [] : list}
              keyExtractor={(r) => r.key}
              renderItem={({ item }) => <PendingCard row={item} oldest={oldest} />}
              refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => void load("refresh")} tintColor={colors.primary} />}
              contentContainerStyle={styles.listContent}
              showsVerticalScrollIndicator={false}
              ListEmptyComponent={loading ? <SkeletonList /> : error ? null : (
                <EmptyState icon="checkmark-circle-outline" title={tab.value === "overdue" ? "Nothing is overdue" : "Nothing waiting"} subtitle={tab.value === "overdue" ? `No GRN or pick-list has waited over ${overdueHours} h.` : "All caught up."} />
              )}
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
  head: { paddingHorizontal: spacing.lg, paddingTop: spacing.md, gap: spacing.md },
  picker: { flexDirection: "row", alignItems: "center", backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, paddingHorizontal: spacing.md, paddingVertical: spacing.md },
  pickerLabel: { ...typography.label, color: colors.textSecondary, textTransform: "uppercase", marginRight: spacing.md },
  pickerValue: { ...typography.bodyStrong, color: colors.textPrimary, flex: 1 },
  heroShadow: { borderRadius: radius.xl, ...shadow.raised },
  hero: { borderRadius: radius.xl, padding: spacing.lg, flexDirection: "row", alignItems: "center", gap: spacing.lg },
  heroLeft: { flex: 1 },
  heroKicker: { ...typography.label, color: colors.textOnDarkMuted, letterSpacing: 0.8 },
  heroValue: { fontSize: 44, fontWeight: "800", marginTop: 2 },
  heroSub: { ...typography.caption, color: colors.textOnDarkSecondary },
  heroRight: { gap: spacing.md, alignItems: "flex-end" },
  heroStat: { fontSize: 20, fontWeight: "800", color: colors.textOnDarkPrimary, textAlign: "right" },
  controls: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  controlLabel: { ...typography.caption, color: colors.textSecondary },
  segmented: { flex: 1, flexDirection: "row", backgroundColor: colors.surfaceAlt, borderRadius: radius.md, padding: 3 },
  segment: { flex: 1, paddingVertical: 7, borderRadius: radius.md - 3, alignItems: "center" },
  segmentOn: { backgroundColor: colors.primary },
  segmentText: { ...typography.label, color: colors.textSecondary },
  segmentTextOn: { color: colors.textOnPrimary },
  exportPill: { width: 40, height: 36, alignItems: "center", justifyContent: "center", borderRadius: radius.md, borderWidth: 1, borderColor: colors.primary },
  error: { backgroundColor: colors.dangerSoft, borderRadius: radius.lg, padding: spacing.md },
  errorText: { ...typography.body, color: colors.dangerText },
  retry: { ...typography.bodyStrong, color: colors.dangerText, marginTop: spacing.xs, textDecorationLine: "underline" },
  listContent: { padding: spacing.lg, paddingBottom: spacing.xxxl },
  card: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, marginBottom: spacing.md, gap: spacing.md, ...shadow.card },
  cardOverdue: { borderLeftWidth: 4, borderLeftColor: colors.danger },
  cardTop: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  kindChip: { width: 38, height: 38, borderRadius: radius.md, alignItems: "center", justifyContent: "center" },
  reference: { ...typography.subtitle, color: colors.textPrimary },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  ageRow: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  age: { fontSize: 22, fontWeight: "800", minWidth: 78 },
  track: { height: 8, borderRadius: radius.pill, backgroundColor: colors.surfaceAlt, overflow: "hidden" },
  fill: { height: 8, borderRadius: radius.pill },
  metrics: { flexDirection: "row", borderTopWidth: 1, borderTopColor: colors.border, paddingTop: spacing.md },
  metric: { flex: 1 },
  metricValue: { fontSize: 17, fontWeight: "800", color: colors.textPrimary },
  metricZero: { color: colors.textMuted, fontWeight: "600" },
  metricLabel: { ...typography.caption, color: colors.textSecondary, marginTop: 1 },
}));
