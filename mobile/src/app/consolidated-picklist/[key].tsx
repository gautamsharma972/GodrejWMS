import { useLocalSearchParams } from "expo-router";
import { useCallback, useState } from "react";
import { FlatList, RefreshControl, ScrollView, Text, View } from "react-native";
import { getConsolidatedPickCards } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { Card } from "../../components/ui/Card";
import { EmptyState } from "../../components/ui/EmptyState";
import { FullScreenModal } from "../../components/ui/FullScreenModal";
import { MaterialPickList } from "../../components/MaterialPickList";
import { Screen } from "../../components/ui/Screen";
import { SkeletonList } from "../../components/ui/Skeleton";
import { colors, radius, spacing, typography, themed } from "../../theme";
import type { ConsolidatedPickVehicleDto } from "../../types/api";
import { useAutoRefresh } from "../../utils/useAutoRefresh";

/** true: one card per material listing its locations (MaterialPickList). false: the earlier view, one card per location.
 * The web page has the same switch. A rack always shows one card per location, in walking order. */
const GROUP_BY_MATERIAL: boolean = true;

/** More deliveries than this on one card are shown after tapping it. */
const INLINE_VEHICLES = 2;

function VehicleRow({ vehicle }: { vehicle: ConsolidatedPickVehicleDto }) {
  return (
    <View>
      <View style={styles.vehicle}>
        <Text style={styles.vehicleName}>
          <Text style={styles.vehicleKind}>{vehicle.kind}: </Text>
          {vehicle.name}
        </Text>
        <Text style={styles.vehicleQty}>{vehicle.doneBoxes}/{vehicle.boxes} boxes</Text>
      </View>
      {vehicle.destinations?.length ? (
        <Text style={styles.destination}>
          <Text style={styles.vehicleKind}>Destination: </Text>
          {vehicle.destinations.join(", ")}
        </Text>
      ) : null}
    </View>
  );
}

/** One AOP code: a card per material, PKM and location. For information only. */
export default function ConsolidatedPickCardsScreen() {
  const { key, aop, mine, rack } = useLocalSearchParams<{ key: string; aop?: string; mine?: string; rack?: string }>();
  const { token } = useAuth();
  const aopId = Number(key);
  const fetcher = useCallback(
    () => getConsolidatedPickCards(token as string, rack ? undefined : aopId || undefined, mine === undefined ? undefined : mine === "1", rack || undefined),
    [token, aopId, mine, rack],
  );
  const { data, error, isRefreshing, refresh } = useAutoRefresh(token ? fetcher : null);
  const [detailKey, setDetailKey] = useState<string | null>(null);
  // Looked up in the latest data, so the sheet follows the refresh and closes once the card has been picked.
  const detail = data?.cards.find((c) => c.key === detailKey);

  return (
    <Screen padded>
      <Text style={styles.heading}>{aop}</Text>
      {data ? <Text style={styles.meta}>{data.doneBoxes}/{data.totalBoxes} boxes picked · {data.percentDone}% done</Text> : null}
      {error ? <Text style={styles.error}>{data ? `Could not refresh: ${error}` : error}</Text> : null}
      {!data ? (
        error ? null : <SkeletonList />
      ) : GROUP_BY_MATERIAL && !rack ? (
        <MaterialPickList
          cards={data.cards}
          refreshing={isRefreshing}
          onRefresh={refresh}
          empty={<EmptyState title="Nothing to pick" subtitle="No pick-list of this AOP code is waiting now." />}
        />
      ) : (
        <FlatList
          style={styles.list}
          data={data.cards}
          keyExtractor={(c) => c.key}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={refresh} />}
          contentContainerStyle={styles.content}
          ListEmptyComponent={<EmptyState title="Nothing to pick" subtitle="No pick-list of this AOP code is waiting now." />}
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
                    <Text style={styles.meta}>{r.doneBoxes}/{r.boxes}</Text>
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

const styles = themed(() => ({
  flex: { flex: 1 },
  list: { flex: 1 },
  content: { paddingTop: spacing.md, paddingBottom: spacing.xxl },
  heading: { ...typography.title, color: colors.textPrimary },
  card: { marginBottom: spacing.md },
  row: { flexDirection: "row", justifyContent: "space-between", gap: spacing.md },
  label: { ...typography.caption, color: colors.textMuted },
  location: { ...typography.display, color: colors.primaryLink },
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
  destination: { ...typography.caption, color: colors.textPrimary, fontWeight: "700", marginTop: 2 },
  vehicleQty: { ...typography.caption, color: colors.textPrimary, fontWeight: "700" },
  more: { ...typography.caption, color: colors.primaryLink, fontWeight: "700" },
  detailBlock: { borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md, marginTop: spacing.md },
  error: { color: colors.dangerText, marginTop: spacing.sm },
}));
