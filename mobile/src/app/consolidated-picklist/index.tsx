import { useRouter } from "expo-router";
import { useCallback } from "react";
import { FlatList, RefreshControl, StyleSheet, Text, View } from "react-native";
import { getConsolidatedPickList } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { Card } from "../../components/ui/Card";
import { EmptyState } from "../../components/ui/EmptyState";
import { Screen } from "../../components/ui/Screen";
import { SkeletonList } from "../../components/ui/Skeleton";
import { colors, spacing, typography } from "../../theme";
import { useAutoRefresh } from "../../utils/useAutoRefresh";

/** Everything still to be picked across all pullouts, by Brand code + AOP code. For information only. */
export default function ConsolidatedPickListScreen() {
  const { token } = useAuth();
  const router = useRouter();
  const fetcher = useCallback(() => getConsolidatedPickList(token as string), [token]);
  const { data, error, isRefreshing, refresh } = useAutoRefresh(token ? fetcher : null);

  return (
    <Screen padded>
      {error ? <Text style={styles.error}>{data ? `Could not refresh: ${error}` : error}</Text> : null}
      {!data ? (
        error ? null : <SkeletonList />
      ) : (
        <FlatList
          style={styles.list}
          data={data.groups}
          keyExtractor={(g) => `${g.brandId ?? 0}-${g.aopDescriptionId ?? 0}`}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={refresh} />}
          contentContainerStyle={styles.content}
          ListHeaderComponent={
            data.groups.length ? (
              <Text style={styles.total}>
                {data.totalBoxes} boxes to pick · {data.orderCount} pullout(s)
              </Text>
            ) : null
          }
          ListEmptyComponent={<EmptyState title="Nothing left to pick" subtitle="Every uploaded pick has been submitted." />}
          renderItem={({ item }) => (
            <Card
              style={styles.card}
              onPress={() =>
                router.push({
                  pathname: "/consolidated-picklist/[key]",
                  params: { key: `${item.brandId ?? 0}-${item.aopDescriptionId ?? 0}`, brand: item.brandCode, aop: item.aopCode },
                })
              }
            >
              <View style={styles.row}>
                <View style={styles.codes}>
                  <Text style={styles.label}>BRAND CODE</Text>
                  <Text style={styles.code}>{item.brandCode}</Text>
                  <Text style={styles.label}>AOP CODE</Text>
                  <Text style={styles.code}>{item.aopCode}</Text>
                </View>
                <View style={styles.qty}>
                  <Text style={styles.boxes}>{item.totalBoxes}</Text>
                  <Text style={styles.meta}>boxes</Text>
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

const styles = StyleSheet.create({
  list: { flex: 1 },
  content: { paddingBottom: spacing.xxl },
  total: { ...typography.subtitle, color: colors.textPrimary, marginBottom: spacing.md },
  card: { marginBottom: spacing.md },
  row: { flexDirection: "row", justifyContent: "space-between", gap: spacing.md },
  codes: { flex: 1 },
  label: { ...typography.caption, color: colors.textMuted },
  code: { ...typography.subtitle, color: colors.textPrimary, marginBottom: spacing.xs },
  qty: { alignItems: "flex-end" },
  boxes: { ...typography.display, color: colors.primary },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  error: { color: colors.dangerText, marginBottom: spacing.sm },
});
