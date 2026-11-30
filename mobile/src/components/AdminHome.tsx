import { StatusBar } from "expo-status-bar";
import { useFocusEffect, useRouter } from "expo-router";
import { useCallback, useState } from "react";
import { RefreshControl, ScrollView, StyleSheet, Text, TouchableOpacity, View } from "react-native";
import {
  getDashboardSummary,
  getReport,
  getInwardHistory,
  getPickerPulloutQueue,
  getPickerPutawayQueue,
  getPulloutQueue,
} from "../api/endpoints";
import { useAuth } from "../auth/AuthContext";
import { REPORTS, num } from "../reports/definitions";
import { colors, radius, shadow, spacing, typography } from "../theme";
import type { StockSummaryDto } from "../types/api";
import { lightTap } from "../utils/haptics";
import { AppIcon } from "./ui/AppIcon";
import { BarRow } from "./ui/BarRow";
import { Card } from "./ui/Card";
import { ChipRow } from "./ui/ChipRow";
import { EmptyState } from "./ui/EmptyState";
import { KpiTile, type KpiTone } from "./ui/KpiTile";
import { Screen } from "./ui/Screen";
import { SkeletonList } from "./ui/Skeleton";

/** Reports pinned on the landing page; "All reports" opens the full list. */
const QUICK_REPORT_KEYS = [
  "operations",
  "pending-confirmation",
  "inward-exceptions",
  "pullout-exceptions",
  "reconciliation",
  "material-stock",
  "location-stock",
  "inventory-utilization",
];

/** A small count on a quick-link card, shown only when there is something to look at. */
function countBadge(value: number): string {
  return value > 99 ? "99+" : String(value);
}

interface QueueTile {
  key: string;
  label: string;
  route: string;
  fetchCount: (token: string) => Promise<number>;
}

function toneForCount(value: number): KpiTone {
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

  // The same three work queues the task-based home shows, with the same access rules.
  const queues: QueueTile[] = [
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
  const [season, setSeason] = useState("all");
  // Reconciliation is not part of the summary, so its issue count is fetched separately and never blocks the page.
  const [reconciliationIssues, setReconciliationIssues] = useState<number | null>(null);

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
        <StatusBar style="dark" />
        {header}
        <SkeletonList />
      </Screen>
    );
  }

  const seasons = data?.bySeason ?? [];
  const shownSeasons = season === "all" ? seasons : seasons.filter((s) => String(s.seasonId) === season);
  const maxSeason = Math.max(1, ...seasons.map((s) => s.totalQuantityBoxes));
  const usedCapacity = data ? Math.max(0, data.totalCapacityBoxes - data.freeCapacityBoxes) : 0;
  const capacityPercent = data && data.totalCapacityBoxes > 0 ? (usedCapacity / data.totalCapacityBoxes) * 100 : 0;
  // Counts for the report cards that have an obvious "how many need attention" number: pending work and exceptions come from the
  // dashboard summary, reconciliation issues from its own report.
  const badges: Record<string, { count: number; tone: "warning" | "danger" }> = {};
  if (data) {
    badges["pending-confirmation"] = { count: data.pendingPutawayTransactions + data.pendingPulloutTransactions, tone: "warning" };
    badges["inward-exceptions"] = { count: data.exceptionLineCount, tone: "danger" };
  }
  if (reconciliationIssues !== null) {
    badges.reconciliation = { count: reconciliationIssues, tone: "danger" };
  }
  const quickReports = QUICK_REPORT_KEYS.map((k) => REPORTS.find((r) => r.key === k)).filter(Boolean) as typeof REPORTS;

  return (
    <Screen edges={["top"]}>
      <StatusBar style="dark" />
      <ScrollView
        contentContainerStyle={styles.page}
        showsVerticalScrollIndicator={false}
        refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={() => load(true)} tintColor={colors.primary} />}
      >
        {header}
        {error ? <Text style={styles.error}>{error}</Text> : null}

        {queues.length > 0 ? (
          <>
            <Text style={styles.section}>Needs your attention</Text>
            <View style={styles.kpis}>
              {queues.map((q) => {
                const value = counts[q.key];
                return (
                  <KpiTile
                    key={q.key}
                    label={q.label}
                    value={value == null ? "…" : value < 0 ? "!" : num(value, 0)}
                    hint={value == null ? "Loading" : value < 0 ? "Could not load" : "Tap to open"}
                    tone={value == null ? "primary" : toneForCount(value)}
                    onPress={() => go(q.route)}
                  />
                );
              })}
            </View>
          </>
        ) : null}

        {canReports ? (
          <>
            <Text style={styles.section}>Reports</Text>
            <View style={styles.quickGrid}>
              {quickReports.map((r) => {
                const badge = badges[r.key];
                const showBadge = badge !== undefined && badge.count > 0;
                return (
                  <TouchableOpacity
                    key={r.key}
                    style={styles.quick}
                    activeOpacity={0.75}
                    onPress={() => openReport(r.key)}
                    accessibilityRole="button"
                    accessibilityLabel={showBadge ? `${r.title}, ${badge.count} need attention` : r.title}
                  >
                    {showBadge ? (
                      <View style={[styles.badge, badge.tone === "danger" ? styles.badgeDanger : styles.badgeWarning]}>
                        <Text style={styles.badgeText}>{countBadge(badge.count)}</Text>
                      </View>
                    ) : null}
                    <View style={styles.quickIcon}>
                      <AppIcon name={r.icon} size={20} color={colors.primary} />
                    </View>
                    <Text style={styles.quickText} numberOfLines={2}>{r.title}</Text>
                  </TouchableOpacity>
                );
              })}
              <TouchableOpacity style={styles.quick} activeOpacity={0.75} onPress={() => go("/reports")}>
                <View style={[styles.quickIcon, styles.quickIconAll]}>
                  <AppIcon name="apps-outline" size={20} color={colors.onSolid} />
                </View>
                <Text style={styles.quickText}>All reports</Text>
              </TouchableOpacity>
            </View>
          </>
        ) : null}

        {data ? (
          <>
            <Text style={styles.section}>Stock and capacity</Text>
            <View style={styles.kpis}>
              <KpiTile
                label="Stock (boxes)"
                value={num(data.totalStockBoxes, 0)}
                hint={`${num(data.totalActiveMaterials, 0)} active materials`}
                onPress={canReports ? () => openReport("material-stock") : undefined}
              />
              <KpiTile
                label="Locations used"
                value={`${num(data.occupancyPercent, 1)}%`}
                hint={`${num(data.occupiedPalletPositions, 0)} of ${num(data.totalPalletPositions, 0)}`}
                tone={data.occupancyPercent >= 90 ? "danger" : data.occupancyPercent >= 75 ? "warning" : "success"}
                onPress={canReports ? () => openReport("inventory-utilization") : undefined}
              />
              <KpiTile
                label="Free capacity"
                value={num(data.freeCapacityBoxes, 0)}
                hint="boxes"
                tone="info"
                onPress={canReports ? () => openReport("inventory-utilization") : undefined}
              />
              <KpiTile
                label="Empty locations"
                value={num(data.emptyLocationCount, 0)}
                hint={`${num(data.fullLocationCount, 0)} full`}
                tone="info"
                onPress={canReports ? () => openReport("location-stock") : undefined}
              />
            </View>
            <Card style={styles.card} onPress={canReports ? () => openReport("inventory-utilization") : undefined}>
              <BarRow
                label="Capacity in use"
                percent={capacityPercent}
                valueText={`${num(usedCapacity, 0)} / ${num(data.totalCapacityBoxes, 0)} boxes`}
                color={capacityPercent >= 90 ? colors.danger : capacityPercent >= 75 ? colors.warning : colors.primary}
              />
              <BarRow label="Locations occupied" percent={data.occupancyPercent} valueText={`${num(data.occupancyPercent, 1)}%`} color={colors.info} />
            </Card>

            <Text style={styles.section}>Waiting on someone</Text>
            <View style={styles.kpis}>
              <KpiTile
                label="Pending put-away"
                value={num(data.pendingPutawayTransactions, 0)}
                hint={`${num(data.pendingPutawayBoxes, 0)} boxes`}
                tone={data.pendingPutawayTransactions > 0 ? "warning" : "success"}
                onPress={canReports ? () => openReport("pending-confirmation") : undefined}
              />
              <KpiTile
                label="Pending pull-out"
                value={num(data.pendingPulloutTransactions, 0)}
                tone={data.pendingPulloutTransactions > 0 ? "warning" : "success"}
                onPress={canReports ? () => openReport("pending-confirmation") : undefined}
              />
              <KpiTile
                label="Exception lines"
                value={num(data.exceptionLineCount, 0)}
                tone={data.exceptionLineCount > 0 ? "danger" : "success"}
                onPress={canReports ? () => openReport("inward-exceptions", { preset: "30d" }) : undefined}
              />
              <KpiTile
                label="Reserved locations"
                value={num(data.reservedLocationCount, 0)}
                tone="info"
                onPress={canReports ? () => openReport("reservation-lookup") : undefined}
              />
            </View>

            <Text style={styles.section}>Today</Text>
            <View style={styles.kpis}>
              <KpiTile
                label="Inward GRNs"
                value={num(data.todayInwardTransactions, 0)}
                hint={`${num(data.todayInwardBoxes, 0)} boxes`}
                onPress={canReports ? () => openReport("operations", { kind: "InwardTransactions", preset: "today" }) : undefined}
              />
              <KpiTile
                label="Confirmed boxes"
                value={num(data.todayConfirmedBoxes, 0)}
                tone="success"
                onPress={canReports ? () => openReport("operations", { kind: "InwardPutaway", preset: "today" }) : undefined}
              />
              <KpiTile
                label="Pull-outs"
                value={num(data.todayPulloutTransactions, 0)}
                hint={`${num(data.todayPulloutBoxes, 0)} boxes`}
                onPress={canReports ? () => openReport("operations", { kind: "OutwardTransactions", preset: "today" }) : undefined}
              />
              <KpiTile
                label="Picked boxes"
                value={num(data.todayPickedBoxes, 0)}
                tone="success"
                onPress={canReports ? () => openReport("operations", { kind: "PickingDetails", preset: "today" }) : undefined}
              />
            </View>

            {data.virtualLocationsInUse > 0 ? (
              <Card style={styles.card} onPress={canReports ? () => openReport("location-stock") : undefined}>
                <Text style={styles.cardTitle}>Overflow (virtual) locations</Text>
                <Text style={styles.cardBody}>
                  {num(data.virtualLocationsInUse, 0)} in use, holding {num(data.virtualStockBoxes, 0)} boxes.
                </Text>
              </Card>
            ) : null}

            <Text style={styles.section}>Stock by season</Text>
            {seasons.length > 1 ? (
              <ChipRow
                chips={[{ key: "all", label: "All" }, ...seasons.map((s) => ({ key: String(s.seasonId), label: s.seasonName }))]}
                selectedKey={season}
                onSelect={setSeason}
              />
            ) : null}
            <Card style={styles.card}>
              {shownSeasons.length === 0 ? (
                <Text style={styles.cardBody}>No stock recorded by season.</Text>
              ) : (
                shownSeasons.map((s) => (
                  <BarRow
                    key={s.seasonId}
                    label={s.seasonName}
                    percent={(s.totalQuantityBoxes / maxSeason) * 100}
                    valueText={`${num(s.totalQuantityBoxes, 0)} boxes · ${num(s.materialCount, 0)} materials`}
                    onPress={canReports ? () => openReport("material-stock") : undefined}
                  />
                ))
              )}
            </Card>
          </>
        ) : (
          <EmptyState icon="alert-circle-outline" title="Dashboard unavailable" subtitle={error ?? "Pull down to try again."} />
        )}
      </ScrollView>
    </Screen>
  );
}

const styles = StyleSheet.create({
  page: { padding: spacing.lg, paddingBottom: spacing.xxxl },
  header: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginBottom: spacing.sm },
  headerCopy: { flex: 1 },
  eyebrow: { ...typography.label, color: colors.textSecondary, letterSpacing: 0.8 },
  greeting: { ...typography.display, color: colors.textPrimary },
  updated: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  avatar: {
    width: 44,
    height: 44,
    borderRadius: 22,
    backgroundColor: colors.primarySoft,
    alignItems: "center",
    justifyContent: "center",
  },
  avatarText: { ...typography.bodyStrong, color: colors.primaryText },
  section: {
    ...typography.label,
    color: colors.textSecondary,
    textTransform: "uppercase",
    letterSpacing: 0.6,
    marginTop: spacing.lg,
    marginBottom: spacing.sm,
  },
  kpis: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  quickGrid: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  quick: {
    flexBasis: "31%",
    flexGrow: 1,
    backgroundColor: colors.surface,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    padding: spacing.md,
    alignItems: "center",
    ...shadow.card,
  },
  quickIcon: {
    width: 40,
    height: 40,
    borderRadius: 12,
    backgroundColor: colors.primarySoft,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: spacing.xs,
  },
  quickIconAll: { backgroundColor: colors.primary },
  badge: {
    position: "absolute",
    top: 6,
    right: 6,
    minWidth: 20,
    height: 20,
    paddingHorizontal: 5,
    borderRadius: 10,
    alignItems: "center",
    justifyContent: "center",
    zIndex: 1,
  },
  badgeDanger: { backgroundColor: colors.dangerSolid },
  badgeWarning: { backgroundColor: colors.warningSolid },
  badgeText: { fontSize: 11, fontWeight: "800", color: colors.onSolid },
  quickText: { ...typography.caption, color: colors.textPrimary, textAlign: "center", fontWeight: "700" },
  card: { marginTop: spacing.md },
  cardTitle: { ...typography.subtitle, color: colors.textPrimary },
  cardBody: { ...typography.body, color: colors.textSecondary, marginTop: 2 },
  error: { ...typography.body, color: colors.dangerText, backgroundColor: colors.dangerSoft, padding: spacing.md, borderRadius: 12, marginTop: spacing.sm },
});
