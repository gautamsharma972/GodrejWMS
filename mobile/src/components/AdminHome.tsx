import { StatusBar } from "expo-status-bar";
import { useFocusEffect, useRouter } from "expo-router";
import { useCallback, useState } from "react";
import { RefreshControl, ScrollView, Text, TouchableOpacity, View } from "react-native";
import {
  getDashboardStockAging,
  getDashboardSummary,
  getReport,
  getInwardHistory,
  getPickerPulloutQueue,
  getPickerPutawayQueue,
  getPendingInward,
  getPendingPullouts,
  getPulloutQueue,
} from "../api/endpoints";
import { useAuth } from "../auth/AuthContext";
import { REPORTS, num } from "../reports/definitions";
import { colors, shadow, spacing, typography, themed, statusBarStyle } from "../theme";
import type { StockAgingRowDto, StockSummaryDto } from "../types/api";
import { lightTap } from "../utils/haptics";
import { Card } from "./ui/Card";
import { EmptyState } from "./ui/EmptyState";
import {
  AttentionRow,
  OccupancyHero,
  QuickActions,
  ShareBar,
  ReportRail,
  SectionHeader,
  StorageBar,
  TodayCard,
  type QuickAction,
} from "./dashboard/DashboardParts";
import { StockAgeing } from "./dashboard/StockAgeing";
import { Screen } from "./ui/Screen";
import { SkeletonList } from "./ui/Skeleton";

/** Reports pinned on the landing page; "All reports" opens the full list. Anything already reachable from a card above (pending confirmation, inward
 * exceptions, stock, locations, utilization) is left out here. */
const QUICK_REPORT_KEYS = ["operations", "pullout-exceptions", "reconciliation"];

interface SignalRow {
  key: string;
  label: string;
  detail: string;
  value?: string;
  tone: "info" | "success" | "warning" | "danger" | "primary";
  icon: "hourglass-outline" | "warning-outline" | "battery-half-outline" | "log-in-outline";
  onPress?: () => void;
}

interface QueueTile {
  key: string;
  label: string;
  route: string;
  fetchCount: (token: string) => Promise<number>;
}

function toneForCount(value: number): "info" | "success" | "warning" | "danger" {
  if (value < 0) return "danger";
  if (value === 0) return "success";
  return value >= 10 ? "warning" : "info";
}

/** The landing page for admins and head supervisors: the three work queues that need a person, the stock dashboard and quick links to
 * the reports. Every number opens the detail behind it. */
export function AdminHome() {
  const router = useRouter();
  const { token, user, permissions } = useAuth();

  const go = (path: string, params?: Record<string, string>) => {
    lightTap();
    router.push((params ? { pathname: path, params } : path) as never);
  };
  const openReport = (key: string, params?: Record<string, string>) => go("/reports/[key]", { key, ...params });

  const canGrn = permissions.includes("Inward.Create");
  const canConfirmInward = permissions.includes("Inward.Confirm");
  const canPutaway = permissions.includes("Inward.AssignPkm") || canConfirmInward;
  const canPickRole = permissions.includes("Pullout.Pick");
  const canPullout = canPickRole || permissions.includes("Pullout.Confirm");
  const canReports = permissions.includes("Menu.ViewReports");

  const canPendingInward = permissions.includes("Inward.ViewPending");
  const canPendingPullout = permissions.includes("Pullout.ViewPending");

  // The same work queues the task-based home shows, with the same access rules.
  const queues: QueueTile[] = [
    canPendingInward && {
      key: "pending-inward",
      label: "Pending Inward",
      route: "/pending-inward",
      fetchCount: async (t: string) => (await getPendingInward(t)).length,
    },
    canPendingPullout && {
      key: "pending-pullout",
      label: "Pending Pull-out",
      route: "/pending-pullout",
      fetchCount: async (t: string) => (await getPendingPullouts(t)).length,
    },
    canGrn && {
      key: "grn",
      label: "Pending GRNs",
      route: "/inward-history",
      fetchCount: async (t: string) => (await getInwardHistory(t, { pageSize: 1 })).totalCount,
    },
    canPutaway && {
      key: "putaway",
      label: canConfirmInward ? "Put-away review" : "To put away",
      route: "/picker-putaway-queue",
      fetchCount: async (t: string) => (await getPickerPutawayQueue(t, { pageSize: 1 })).totalCount,
    },
    canPullout && {
      key: "pick",
      label: canPickRole ? "Picker pick-list" : "Pullout queue",
      route: "/pullout-queue",
      fetchCount: async (t: string) =>
        canPickRole ? (await getPickerPulloutQueue(t, { pageSize: 1 })).totalCount : (await getPulloutQueue(t, { pageSize: 1 })).totalCount,
    },
  ].filter(Boolean) as QueueTile[];

  const [counts, setCounts] = useState<Record<string, number | null>>({});
  const [data, setData] = useState<StockSummaryDto | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [updatedAt, setUpdatedAt] = useState<Date | null>(null);
  // Reconciliation is not part of the summary, so its issue count is fetched separately and never blocks the page.
  const [reconciliationIssues, setReconciliationIssues] = useState<number | null>(null);
  // Stock ageing rows are also fetched on their own: a slow or failed ageing query never holds up the rest of the dashboard.
  const [aging, setAging] = useState<StockAgingRowDto[] | null>(null);

  const load = useCallback(
    async (refreshing: boolean) => {
      if (!token) return;
      if (refreshing) setIsRefreshing(true);
      else setIsLoading(true);
      setError(null);

      queues.forEach((q) => {
        q.fetchCount(token)
          .then((value) => setCounts((prev) => ({ ...prev, [q.key]: value })))
          .catch(() => setCounts((prev) => ({ ...prev, [q.key]: -1 })));
      });

      getDashboardStockAging(token)
        .then(setAging)
        .catch(() => setAging(null));

      if (permissions.includes("Menu.ViewReports")) {
        getReport<{ issues?: unknown[] }>(token, "reconciliation", {})
          .then((r) => setReconciliationIssues(Array.isArray(r.issues) ? r.issues.length : null))
          .catch(() => setReconciliationIssues(null));
      }

      try {
        setData(await getDashboardSummary(token));
        setUpdatedAt(new Date());
      } catch (e) {
        setError(e instanceof Error ? e.message : "Could not load the dashboard.");
      } finally {
        setIsLoading(false);
        setIsRefreshing(false);
      }
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [token],
  );

  useFocusEffect(
    useCallback(() => {
      load(false);
    }, [load]),
  );

  const initials = (user?.fullName ?? "?")
    .split(" ")
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase())
    .join("");

  const header = (
    <View style={styles.header}>
      <View style={styles.headerCopy}>
        <Text style={styles.eyebrow}>WAREHOUSE DASHBOARD</Text>
        <Text style={styles.greeting}>Hi{user?.fullName ? `, ${user.fullName.split(" ")[0]}` : ""}</Text>
        {updatedAt ? (
          <Text style={styles.updated}>
            Updated {updatedAt.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })} · pull down to refresh
          </Text>
        ) : null}
      </View>
      <TouchableOpacity
        style={styles.avatar}
        activeOpacity={0.72}
        accessibilityRole="button"
        accessibilityLabel="Open account"
        hitSlop={8}
        onPress={() => go("/account")}
      >
        <Text style={styles.avatarText}>{initials}</Text>
      </TouchableOpacity>
    </View>
  );

  if (isLoading && !data) {
    return (
      <Screen edges={["top"]} padded>
        <StatusBar style={statusBarStyle()} />
        {header}
        <SkeletonList />
      </Screen>
    );
  }

  const canProductivity = permissions.includes("Reports.Productivity");
  const canInventory = canReports;
  const canConsolidated = canPullout;
  // Counts for the report cards that have an obvious "how many need attention" number: pending work and exceptions come from the
  // dashboard summary, reconciliation issues from its own report.
  const badges: Record<string, { count: number; tone: "warning" | "danger" }> = {};
  if (reconciliationIssues !== null) {
    badges.reconciliation = { count: reconciliationIssues, tone: "danger" };
  }
  const quickReports = QUICK_REPORT_KEYS.map((k) => REPORTS.find((r) => r.key === k)).filter(Boolean) as typeof REPORTS;

  const quickActions: QuickAction[] = [
    canInventory && { key: "inventory", label: "Inventory", icon: "layers-outline" as const, onPress: () => openReport("material-stock") },
    canConsolidated && { key: "picklist", label: "Pick-list", icon: "list-outline" as const, onPress: () => go("/consolidated-picklist") },
    // The 3D model of the warehouse (same viewer and permission as the web Warehouse 3D page).
    permissions.includes("Menu.ViewWarehouse3D") && { key: "warehouse-3d", label: "3D view", icon: "cube-outline" as const, onPress: () => go("/warehouse-3d") },
    // Productivity analysis when the organisation has it switched on and the user may open it; otherwise the reports list.
    canProductivity
      ? { key: "productivity", label: "Productivity", icon: "stats-chart-outline" as const, primary: true, onPress: () => go("/productivity") }
      : canReports && { key: "reports", label: "Reports", icon: "bar-chart-outline" as const, primary: true, onPress: () => go("/reports") },
  ].filter(Boolean) as QuickAction[];

  const queueIcons: Record<string, "document-text-outline" | "file-tray-stacked-outline" | "car-outline" | "bus-outline"> = {
    "pending-inward": "bus-outline",
    "pending-pullout": "car-outline",
    grn: "document-text-outline",
    putaway: "file-tray-stacked-outline",
    pick: "car-outline",
  };

  return (
    <Screen edges={["top"]}>
      <StatusBar style={statusBarStyle()} />
      <ScrollView
        contentContainerStyle={styles.page}
        showsVerticalScrollIndicator={false}
        refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={() => load(true)} tintColor={colors.primary} />}
      >
        {header}
        {error ? <Text style={styles.error}>{error}</Text> : null}

        {data ? (
          <>
            <OccupancyHero
              occupancyPercent={data.occupancyPercent}
              occupied={num(data.occupiedPalletPositions, 0)}
              total={num(data.totalPalletPositions, 0)}
              stockBoxes={num(data.totalStockBoxes, 0)}
              capacityBoxes={num(data.totalCapacityBoxes, 0)}
              onPress={canReports ? () => openReport("inventory-utilization") : undefined}
            />
            <QuickActions actions={quickActions} />
          </>
        ) : null}

        {queues.length > 0 ? (
          <>
            <SectionHeader title="Needs your attention" caption="Queues waiting on a person" />
            <Card style={styles.attentionCard}>
              {queues.map((q, i) => {
                const value = counts[q.key];
                return (
                  <AttentionRow
                    key={q.key}
                    label={q.label}
                    icon={queueIcons[q.key] ?? "document-text-outline"}
                    value={value == null ? "…" : value < 0 ? "!" : num(value, 0)}
                    tone={value == null ? "primary" : toneForCount(value)}
                    onPress={() => go(q.route)}
                    last={i === queues.length - 1}
                  />
                );
              })}
            </Card>
          </>
        ) : null}

        {aging ? <StockAgeing rows={aging} /> : null}

        {data ? (
          <>
            <SectionHeader title="Overview" caption="Stock and warehouse footprint" />
            <StorageBar
              total={data.totalPalletPositions}
              segments={[
                { key: "full", label: "Full", value: data.fullLocationCount, color: colors.primaryLink },
                { key: "partial", label: "Partly filled", value: Math.max(0, data.occupiedPalletPositions - data.fullLocationCount), color: colors.accent2 },
                // No stock yet, but held for a pending put-away.
                { key: "reserved", label: "Reserved", value: Math.max(0, data.totalPalletPositions - data.occupiedPalletPositions - data.emptyLocationCount), color: "#8b5cf6" },
                { key: "empty", label: "Empty", value: data.emptyLocationCount, color: colors.neutralBar, textColor: colors.neutralBarText },
              ]}
              footer={[
                { label: "Active racks", value: num(data.totalRacks, 0) },
                { label: "Active materials", value: num(data.totalActiveMaterials, 0) },
              ]}
              onPress={canReports ? () => openReport("location-stock") : undefined}
            />

            <SectionHeader title="Operations" caption="Today and what needs a look" />
            <TodayCard
              columns={[
                {
                  label: "Inward today",
                  icon: "download-outline",
                  value: num(data.todayInwardTransactions, 0),
                  detail: `${num(data.todayInwardBoxes, 0)} boxes received · ${num(data.todayConfirmedBoxes, 0)} put away`,
                  onPress: canReports ? () => openReport("operations", { kind: "InwardTransactions", preset: "today" }) : undefined,
                },
                {
                  label: "Outward today",
                  icon: "share-outline",
                  value: num(data.todayPulloutTransactions, 0),
                  detail: `${num(data.todayPulloutBoxes, 0)} boxes ordered · ${num(data.todayPickedBoxes, 0)} picked`
                    + (data.todayLoadingCompletedTransactions != null ? ` · ${num(data.todayLoadingCompletedTransactions, 0)} loading completed` : ""),
                  onPress: canReports ? () => openReport("operations", { kind: "OutwardTransactions", preset: "today" }) : undefined,
                },
              ]}
            />
            <Card style={styles.signals}>
              {([
                {
                  key: "pending",
                  label: "Pending confirmation",
                  detail: `${num(data.pendingPutawayTransactions, 0)} GRN · ${num(data.pendingPulloutTransactions, 0)} pullout`,
                  value: num(data.pendingPutawayTransactions + data.pendingPulloutTransactions, 0),
                  tone: data.pendingPutawayTransactions + data.pendingPulloutTransactions > 0 ? "warning" : "success",
                  icon: "hourglass-outline",
                  onPress: canReports ? () => openReport("pending-confirmation") : undefined,
                },
                {
                  key: "exceptions",
                  label: "Exceptions",
                  detail: "Open partial or failed lines",
                  value: num(data.exceptionLineCount, 0),
                  tone: data.exceptionLineCount > 0 ? "danger" : "success",
                  icon: "warning-outline",
                  onPress: canReports ? () => openReport("inward-exceptions", { preset: "30d" }) : undefined,
                },
                {
                  key: "low",
                  label: "Low stock locations",
                  detail: "At or below 10% pallet size",
                  value: num(data.lowStockLocationCount, 0),
                  tone: data.lowStockLocationCount > 0 ? "warning" : "success",
                  icon: "battery-half-outline",
                  onPress: canReports ? () => openReport("location-stock") : undefined,
                },
              ].filter(Boolean) as SignalRow[]).map((r, i, all) => (
                <AttentionRow
                  key={r.key}
                  label={r.label}
                  detail={r.detail}
                  value={r.value}
                  tone={r.tone}
                  icon={r.icon}
                  onPress={r.onPress ?? (() => undefined)}
                  last={i === all.length - 1}
                />
              ))}
            </Card>

            {data.virtualLocationsInUse > 0 ? (
              <ShareBar
                title="Overflow (virtual) locations"
                value={`${num(data.virtualStockBoxes, 0)} boxes`}
                caption={`${num(data.virtualLocationsInUse, 0)} in use · ${num(data.totalStockBoxes > 0 ? (data.virtualStockBoxes / data.totalStockBoxes) * 100 : 0, 1)}% of total stock`}
                percent={data.totalStockBoxes > 0 ? (data.virtualStockBoxes / data.totalStockBoxes) * 100 : 0}
                onPress={canReports ? () => openReport("location-stock") : undefined}
              />
            ) : null}

            {canReports ? (
              <>
                <SectionHeader title="Reports" caption="Jump straight into a report" />
                <ReportRail
                  items={quickReports.map((r) => ({
                    key: r.key,
                    title: r.title,
                    icon: r.icon,
                    badge: badges[r.key],
                    onPress: () => openReport(r.key),
                  }))}
                />
              </>
            ) : null}
          </>
        ) : (
          <EmptyState icon="alert-circle-outline" title="Dashboard unavailable" subtitle={error ?? "Pull down to try again."} />
        )}
      </ScrollView>
    </Screen>
  );
}

const styles = themed(() => ({
  page: { padding: spacing.lg, paddingBottom: spacing.xxxl },
  header: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginBottom: spacing.lg },
  headerCopy: { flex: 1 },
  eyebrow: { ...typography.label, color: colors.primaryLink, letterSpacing: 1 },
  greeting: { ...typography.display, color: colors.textPrimary, marginTop: 2 },
  updated: { ...typography.caption, color: colors.textMuted, marginTop: 2 },
  avatar: {
    width: 46,
    height: 46,
    borderRadius: 23,
    backgroundColor: colors.primary,
    alignItems: "center",
    justifyContent: "center",
    ...shadow.card,
  },
  avatarText: { ...typography.bodyStrong, color: colors.onSolid },
  grid: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  attentionCard: { paddingVertical: spacing.xs },
  signals: { marginTop: spacing.md, paddingVertical: spacing.xs },
  card: { marginTop: spacing.md },
  cardTitle: { ...typography.subtitle, color: colors.textPrimary },
  cardBody: { ...typography.body, color: colors.textSecondary, marginTop: 2 },
  error: { ...typography.body, color: colors.dangerText, backgroundColor: colors.dangerSoft, padding: spacing.md, borderRadius: 12, marginBottom: spacing.md },
}));
