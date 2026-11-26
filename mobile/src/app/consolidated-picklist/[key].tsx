import { useLocalSearchParams } from "expo-router";
import { useCallback, useState } from "react";
import { FlatList, RefreshControl, ScrollView, StyleSheet, Text, View } from "react-native";
import { getConsolidatedPickCards } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { Card } from "../../components/ui/Card";
import { EmptyState } from "../../components/ui/EmptyState";
import { FullScreenModal } from "../../components/ui/FullScreenModal";
import { Screen } from "../../components/ui/Screen";
import { SkeletonList } from "../../components/ui/Skeleton";
import { colors, radius, spacing, typography } from "../../theme";
import type { ConsolidatedPickVehicleDto } from "../../types/api";
import { useAutoRefresh } from "../../utils/useAutoRefresh";

/** More deliveries than this on one card are shown after tapping it. */
const INLINE_VEHICLES = 2;

function VehicleRow({ vehicle }: { vehicle: ConsolidatedPickVehicleDto }) {
  return (
    <View style={styles.vehicle}>
      <Text style={styles.vehicleName}>
        <Text style={styles.vehicleKind}>{vehicle.kind}: </Text>
        {vehicle.name}
      </Text>
      <Text style={styles.vehicleQty}>{vehicle.boxes} boxes</Text>
    </View>
  );
}

/** One Brand + AOP group: a card per material, PKM and location. For information only. */
export default function ConsolidatedPickCardsScreen() {
  const { key, brand, aop } = useLocalSearchParams<{ key: string; brand?: string; aop?: string }>();
  const { token } = useAuth();
  const [brandId, aopId] = String(key).split("-").map(Number);
  const fetcher = useCallback(
    () => getConsolidatedPickCards(token as string, brandId || undefined, aopId || undefined),
    [token, brandId, aopId],
  );
  const { data, error, isRefreshing, refresh } = useAutoRefresh(token ? fetcher : null);
  const [detailKey, setDetailKey] = useState<string | null>(null);
  // Looked up in the latest data, so the sheet follows the refresh and closes once the card has been picked.
  const detail = data?.cards.find((c) => c.key === detailKey);

  return (
    <Screen padded>
      <Text style={styles.heading}>
        {brand} · {aop}
      </Text>
      {data ? <Text style={styles.meta}>{data.totalBoxes} boxes to pick</Text> : null}
      {error ? <Text style={styles.error}>{data ? `Could not refresh: ${error}` : error}</Text> : null}
      {!data ? (
        error ? null : <SkeletonList />
      ) : (
        <FlatList
          style={styles.list}
          data={data.cards}
          keyExtractor={(c) => c.key}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={refresh} />}
          contentContainerStyle={styles.content}
          ListEmptyComponent={<EmptyState title="All picked" subtitle="Every pick of this Brand + AOP code has been submitted." />}
          renderItem={({ item }) => {
            const many = item.vehicles.length > INLINE_VEHICLES;
            return (
              <Card style={styles.card} onPress={many ? () => setDetailKey(item.key) : undefined}>
                <View style={styles.row}>
                  <View style={styles.flex}>
                    <Text style={styles.label}>{item.onVehicleBoxes > 0 ? "STILL ON THE VEHICLE" : "PICK FROM"}</Text>
                    <Text style={styles.location}>{item.locationCode}</Text>
                  </View>
                  <View style={styles.qty}>
                    <Text style={styles.boxes}>{item.boxes}</Text>
                    <Text style={styles.meta}>boxes</Text>
                  </View>
                </View>
                {item.warehouseCode ? <Text style={styles.meta}>Warehouse {item.warehouseCode}</Text> : null}
                <Text style={styles.description}>{item.materialDescription}</Text>
                <Text style={styles.meta}>
                  Material {item.materialNumber} · PKM {item.mfgMonthLabel}
                </Text>
                {item.onVehicleBoxes > 0 ? (
                  <Text style={styles.warning}>
                    {item.onVehicleBoxes} box(es) may still be on the inward vehicle, not yet put away at {item.locationCode}.
                  </Text>
                ) : null}
                <View style={styles.footer}>
                  {many ? (
                    <Text style={styles.more}>{item.vehicles.length} deliveries - tap to view vehicles and quantity</Text>
                  ) : (
                    item.vehicles.map((v) => <VehicleRow key={`${v.kind}-${v.name}`} vehicle={v} />)
                  )}
                </View>
              </Card>
            );
          }}
        />
      )}
      <FullScreenModal visible={!!detail} title={detail?.locationCode ?? ""} onClose={() => setDetailKey(null)}>
        {detail ? (
          <ScrollView style={styles.list} contentContainerStyle={styles.content}>
            <Text style={styles.description}>{detail.materialDescription}</Text>
            <Text style={styles.meta}>
              Material {detail.materialNumber} · PKM {detail.mfgMonthLabel} · {detail.boxes} boxes
            </Text>
            {detail.vehicles.map((v) => (
              <View key={`${v.kind}-${v.name}`} style={styles.detailBlock}>
                <VehicleRow vehicle={v} />
                {v.references.map((r) => (
                  <View key={r.referenceNumber} style={styles.vehicle}>
                    <Text style={styles.meta}>{r.referenceNumber}</Text>
                    <Text style={styles.meta}>{r.boxes}</Text>
                  </View>
                ))}
              </View>
            ))}
          </ScrollView>
        ) : null}
      </FullScreenModal>
    </Screen>
  );
}

const styles = StyleSheet.create({
  flex: { flex: 1 },
  list: { flex: 1 },
  content: { paddingTop: spacing.md, paddingBottom: spacing.xxl },
  heading: { ...typography.title, color: colors.textPrimary },
  card: { marginBottom: spacing.md },
  row: { flexDirection: "row", justifyContent: "space-between", gap: spacing.md },
  label: { ...typography.caption, color: colors.textMuted },
  location: { ...typography.display, color: colors.primary },
  qty: { alignItems: "flex-end" },
  boxes: { ...typography.display, color: colors.textPrimary },
  description: { ...typography.subtitle, color: colors.textPrimary, marginTop: spacing.sm },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  warning: {
    ...typography.caption,
    color: colors.warningText,
    backgroundColor: colors.warningSoft,
    borderRadius: radius.md,
    padding: spacing.sm,
    marginTop: spacing.sm,
  },
  footer: { borderTopWidth: 1, borderTopColor: colors.border, marginTop: spacing.md, paddingTop: spacing.sm },
  vehicle: { flexDirection: "row", justifyContent: "space-between", gap: spacing.md, marginTop: spacing.xs },
  vehicleName: { ...typography.caption, color: colors.textPrimary, flex: 1, fontWeight: "700" },
  vehicleKind: { color: colors.textMuted, fontWeight: "400" },
  vehicleQty: { ...typography.caption, color: colors.textPrimary, fontWeight: "700" },
  more: { ...typography.caption, color: colors.primary, fontWeight: "700" },
  detailBlock: { borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md, marginTop: spacing.md },
  error: { color: colors.dangerText, marginTop: spacing.sm },
});
