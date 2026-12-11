import { useRouter } from "expo-router";
import { useCallback, useState } from "react";
import { FlatList, RefreshControl, Switch, Text, TouchableOpacity, View } from "react-native";
import { getConsolidatedPickList, getConsolidatedRackList } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { Card } from "../../components/ui/Card";
import { ProgressFill } from "../../components/ui/ProgressFill";
import { EmptyState } from "../../components/ui/EmptyState";
import { Screen } from "../../components/ui/Screen";
import { SkeletonList } from "../../components/ui/Skeleton";
import { colors, radius, spacing, typography, themed } from "../../theme";
import { useAutoRefresh } from "../../utils/useAutoRefresh";

/** Everything to be picked across all pullouts not yet confirmed by the supervisor, by AOP code, with how much is done. For information only. */
export default function ConsolidatedPickListScreen() {
  const { token } = useAuth();
  const router = useRouter();
  // The user's choice between My List (true) and Show All (false); undefined follows the server default (My List once brands are mapped).
  const [mine, setMine] = useState<boolean | undefined>(undefined);
  // By AOP code (the default), or by rack: the racks in order, for a forklift driver walking the warehouse.
  const [view, setView] = useState<"aop" | "rack">("aop");
  const aopFetcher = useCallback(() => getConsolidatedPickList(token as string, mine), [token, mine]);
  const rackFetcher = useCallback(() => getConsolidatedRackList(token as string, mine), [token, mine]);
  const aop = useAutoRefresh(token && view === "aop" ? aopFetcher : null);
  const rack = useAutoRefresh(token && view === "rack" ? rackFetcher : null);
  const { data: aopData, error: aopError, isRefreshing: aopRefreshing, refresh: aopRefresh } = aop;
  const { data: rackData, error: rackError, isRefreshing: rackRefreshing, refresh: rackRefresh } = rack;
  // The scope switch and the headline figures come from whichever view is showing.
  const data = view === "aop" ? aopData : rackData;
  const error = view === "aop" ? aopError : rackError;
  const isRefreshing = view === "aop" ? aopRefreshing : rackRefreshing;
  const refresh = view === "aop" ? aopRefresh : rackRefresh;

  return (
    <Screen padded>
      <View style={styles.segment} accessibilityRole="tablist">
        {([["aop", "By AOP code"], ["rack", "By Rack"]] as const).map(([id, label]) => (
          <TouchableOpacity
            key={id}
            style={[styles.segmentItem, view === id && styles.segmentOn]}
            onPress={() => setView(id)}
            accessibilityRole="tab"
            accessibilityState={{ selected: view === id }}
          >
            <Text style={[styles.segmentText, view === id && styles.segmentTextOn]}>{label}</Text>
          </TouchableOpacity>
        ))}
      </View>
      {data?.hasMapping ? (
        <View style={styles.scope}>
          <View style={styles.scopeText}>
            <Text style={styles.scopeTitle}>{data.mineOnly ? "My List" : "Show All"}</Text>
            <Text style={styles.meta}>{data.mineOnly ? `Brands: ${data.myBrandCodes.join(", ")}` : "Every brand"}</Text>
          </View>
          <Switch
            value={data.mineOnly}
            onValueChange={setMine}
            trackColor={{ false: colors.track, true: colors.successBorder }}
            thumbColor={data.mineOnly ? colors.success : colors.surface}
            accessibilityLabel="Show only my list"
          />
        </View>
      ) : null}
      {error ? <Text style={styles.error}>{data ? `Could not refresh: ${error}` : error}</Text> : null}
      {!data ? (
        error ? null : <SkeletonList />
      ) : view === "rack" && rackData ? (
        <FlatList
          style={styles.list}
          data={rackData.racks}
          keyExtractor={(r) => r.rackCode}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={refresh} />}
          contentContainerStyle={styles.content}
          ListHeaderComponent={
            rackData.racks.length ? (
              <Text style={styles.total}>
                {rackData.doneBoxes}/{rackData.totalBoxes} boxes picked · {rackData.percentDone}% done · {rackData.racks.length} rack(s)
              </Text>
            ) : null
          }
          ListEmptyComponent={
            <EmptyState
              title="Nothing to pick"
              subtitle={rackData.mineOnly
                ? (rackData.myBrandCodes.length === 0
                  ? "No brand is mapped to you yet. Ask your supervisor, or switch to Show All."
                  : `Nothing from your brands (${rackData.myBrandCodes.join(", ")}) is waiting right now.`)
                : "No pick-list is waiting right now."}
            />
          }
          renderItem={({ item }) => (
            <Card
              style={styles.card}
              onPress={() =>
                router.push({
                  pathname: "/consolidated-picklist/[key]",
                  params: { key: "0", rack: item.rackCode, aop: item.fromLocation ? `Rack ${item.rackCode} (${item.fromLocation} to ${item.toLocation})` : `Rack ${item.rackCode}`, mine: rackData.mineOnly ? "1" : "0" },
                })
              }
            >
              <ProgressFill percent={item.percentDone} />
              <View style={styles.row}>
                <View style={styles.codes}>
                  <Text style={styles.label}>RACK</Text>
                  <Text style={styles.code}>{item.rackCode}</Text>
                  {item.fromLocation ? <Text style={styles.meta}>{item.fromLocation} to {item.toLocation}</Text> : null}
                </View>
                <View style={styles.qty}>
                  <Text style={styles.boxes}>{item.doneBoxes}/{item.totalBoxes}</Text>
                  <Text style={styles.meta}>boxes</Text>
                  <Text style={styles.percent}>{item.percentDone}% done</Text>
                </View>
              </View>
              <Text style={styles.meta}>
                {item.locationCount} location(s) · {item.vehicleCount} delivery(ies)
              </Text>
            </Card>
          )}
        />
      ) : view === "rack" ? null : aopData ? (
        <FlatList
          style={styles.list}
          data={aopData.groups}
          keyExtractor={(g) => String(g.aopDescriptionId ?? 0)}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={refresh} />}
          contentContainerStyle={styles.content}
          ListHeaderComponent={
            aopData.groups.length ? (
              <Text style={styles.total}>
                {aopData.doneBoxes}/{aopData.totalBoxes} boxes picked · {aopData.percentDone}% done · {aopData.orderCount} pullout(s)
              </Text>
            ) : null
          }
          ListEmptyComponent={
            <EmptyState
              title="Nothing to pick"
              subtitle={aopData.mineOnly
                ? (aopData.myBrandCodes.length === 0
                  ? "No brand is mapped to you yet. Ask your supervisor, or switch to Show All."
                  : `Nothing from your brands (${aopData.myBrandCodes.join(", ")}) is waiting right now.`)
                : "No pick-list is waiting right now."}
            />
          }
          renderItem={({ item }) => (
            <Card
              style={styles.card}
              onPress={() =>
                router.push({
                  pathname: "/consolidated-picklist/[key]",
                  params: { key: String(item.aopDescriptionId ?? 0), aop: item.aopCode, mine: aopData.mineOnly ? "1" : "0" },
                })
              }
            >
              <ProgressFill percent={item.percentDone} />
              <View style={styles.row}>
                <View style={styles.codes}>
                  <Text style={styles.label}>AOP CODE</Text>
                  <Text style={styles.code}>{item.aopCode}</Text>
                </View>
                <View style={styles.qty}>
                  <Text style={styles.boxes}>{item.doneBoxes}/{item.totalBoxes}</Text>
                  <Text style={styles.meta}>boxes</Text>
                  <Text style={styles.percent}>{item.percentDone}% done</Text>
                </View>
              </View>
              <Text style={styles.meta}>
                {item.locationCount} location(s) · {item.vehicleCount} delivery(ies)
              </Text>
            </Card>
          )}
        />
      ) : null}
    </Screen>
  );
}

const styles = themed(() => ({
  segment: {
    flexDirection: "row",
    backgroundColor: colors.track,
    borderRadius: radius.pill,
    padding: 3,
    marginBottom: spacing.md,
  },
  segmentItem: { flex: 1, alignItems: "center", paddingVertical: spacing.sm, borderRadius: radius.pill },
  segmentOn: { backgroundColor: colors.surface },
  segmentText: { ...typography.subtitle, color: colors.textSecondary },
  segmentTextOn: { color: colors.primaryLink },
  list: { flex: 1 },
  content: { paddingBottom: spacing.xxl },
  scope: {
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "space-between",
    gap: spacing.md,
    backgroundColor: colors.surface,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    paddingVertical: spacing.sm,
    paddingHorizontal: spacing.md,
    marginBottom: spacing.md,
  },
  scopeText: { flex: 1 },
  scopeTitle: { ...typography.subtitle, color: colors.textPrimary },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  total: { ...typography.subtitle, color: colors.textPrimary, marginBottom: spacing.md },
  card: { marginBottom: spacing.md, overflow: "hidden" },
  row: { flexDirection: "row", justifyContent: "space-between", gap: spacing.md },
  codes: { flex: 1 },
  label: { ...typography.caption, color: colors.textMuted },
  code: { ...typography.subtitle, color: colors.textPrimary, marginBottom: spacing.xs },
  qty: { alignItems: "flex-end" },
  percent: { ...typography.caption, color: colors.successText, fontWeight: "800", marginTop: 2 },
  boxes: { ...typography.display, color: colors.primaryLink },
  error: { color: colors.dangerText, marginBottom: spacing.sm },
}));
