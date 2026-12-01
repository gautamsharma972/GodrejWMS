import { useRouter } from "expo-router";
import { useCallback, useState } from "react";
import { FlatList, RefreshControl, Switch, Text, View } from "react-native";
import { getConsolidatedPickList } from "../../api/endpoints";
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
  const fetcher = useCallback(() => getConsolidatedPickList(token as string, mine), [token, mine]);
  const { data, error, isRefreshing, refresh } = useAutoRefresh(token ? fetcher : null);

  return (
    <Screen padded>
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
      ) : (
        <FlatList
          style={styles.list}
          data={data.groups}
          keyExtractor={(g) => String(g.aopDescriptionId ?? 0)}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={refresh} />}
          contentContainerStyle={styles.content}
          ListHeaderComponent={
            data.groups.length ? (
              <Text style={styles.total}>
                {data.doneBoxes}/{data.totalBoxes} boxes picked · {data.percentDone}% done · {data.orderCount} pullout(s)
              </Text>
            ) : null
          }
          ListEmptyComponent={
            <EmptyState
              title="Nothing to pick"
              subtitle={data.mineOnly
                ? (data.myBrandCodes.length === 0
                  ? "No brand is mapped to you yet. Ask your supervisor, or switch to Show All."
                  : `Nothing from your brands (${data.myBrandCodes.join(", ")}) is waiting right now.`)
                : "No pick-list is waiting right now."}
            />
          }
          renderItem={({ item }) => (
            <Card
              style={styles.card}
              onPress={() =>
                router.push({
                  pathname: "/consolidated-picklist/[key]",
                  params: { key: String(item.aopDescriptionId ?? 0), aop: item.aopCode, mine: data.mineOnly ? "1" : "0" },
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
      )}
    </Screen>
  );
}

const styles = themed(() => ({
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
