import type { ReactElement } from "react";
import { useState } from "react";
import { FlatList, RefreshControl, ScrollView, StyleSheet, Text, TouchableOpacity, View } from "react-native";
import { colors, radius, spacing, typography, themed } from "../theme";
import type { ConsolidatedPickCardDto, ConsolidatedPickVehicleDto } from "../types/api";
import { Card } from "./ui/Card";
import { ProgressFill } from "./ui/ProgressFill";
import { FullScreenModal } from "./ui/FullScreenModal";

/** More deliveries than this for one material are shown after tapping. */
const INLINE_VEHICLES = 2;

interface MaterialGroup {
  materialNumber: number;
  description: string;
  boxes: number;
  done: number;
  rows: ConsolidatedPickCardDto[];
  vehicles: ConsolidatedPickVehicleDto[];
}

/** The location cards arrive in walking order, so materials appear in the order of their first location. */
function byMaterial(cards: ConsolidatedPickCardDto[]): MaterialGroup[] {
  const groups = new Map<number, MaterialGroup>();
  for (const card of cards) {
    let group = groups.get(card.materialNumber);
    if (!group) {
      group = { materialNumber: card.materialNumber, description: card.materialDescription, boxes: 0, done: 0, rows: [], vehicles: [] };
      groups.set(card.materialNumber, group);
    }
    group.boxes += card.boxes;
    group.done += card.doneBoxes;
    group.rows.push(card);
    for (const vehicle of card.vehicles) {
      let total = group.vehicles.find((v) => v.kind === vehicle.kind && v.name.toUpperCase() === vehicle.name.toUpperCase());
      if (!total) {
        total = { name: vehicle.name, kind: vehicle.kind, boxes: 0, doneBoxes: 0, references: [], destinations: [] };
        group.vehicles.push(total);
      }
      total.boxes += vehicle.boxes;
      total.doneBoxes += vehicle.doneBoxes ?? 0;
      for (const destination of vehicle.destinations ?? []) {
        if (!total.destinations.some((d) => d.toUpperCase() === destination.toUpperCase())) total.destinations.push(destination);
      }
      for (const ref of vehicle.references) {
        const found = total.references.find((r) => r.referenceNumber === ref.referenceNumber);
        if (found) {
          found.boxes += ref.boxes;
          found.doneBoxes += ref.doneBoxes ?? 0;
        }
        else total.references.push({ ...ref, doneBoxes: ref.doneBoxes ?? 0 });
      }
    }
  }
  for (const group of groups.values()) {
    group.vehicles.sort((a, b) => a.name.localeCompare(b.name));
    group.vehicles.forEach((v) => {
      v.references.sort((a, b) => a.referenceNumber.localeCompare(b.referenceNumber));
      v.destinations.sort((a, b) => a.localeCompare(b));
    });
  }
  // Adding part boxes as floating point can leave tails (0.1 + 0.2); stock has three decimals.
  const round = (value: number) => Math.round(value * 1000) / 1000;
  for (const group of groups.values()) {
    group.boxes = round(group.boxes);
    group.done = round(group.done);
    group.vehicles.forEach((v) => {
      v.boxes = round(v.boxes);
      v.doneBoxes = round(v.doneBoxes);
      v.references.forEach((r) => {
        r.boxes = round(r.boxes);
        r.doneBoxes = round(r.doneBoxes);
      });
    });
  }
  return [...groups.values()];
}

/** Whole per cent, rounded down so that 100 shows only when everything is done (the same rule as the server). */
function percentOf(done: number, total: number): number {
  return total <= 0 ? 0 : Math.min(100, Math.floor((done * 100) / total));
}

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
      <Text style={styles.percent}>{percentOf(vehicle.doneBoxes, vehicle.boxes)}% done</Text>
      {vehicle.destinations?.length ? (
        <Text style={styles.destination}>
          <Text style={styles.vehicleKind}>Destination: </Text>
          {vehicle.destinations.join(", ")}
        </Text>
      ) : null}
    </View>
  );
}

interface Props {
  cards: ConsolidatedPickCardDto[];
  refreshing: boolean;
  onRefresh: () => void;
  empty: ReactElement;
}

/** One card per material: code and description on top, every location (PKM, boxes) below, vehicles at the bottom. */
export function MaterialPickList({ cards, refreshing, onRefresh, empty }: Props) {
  const materials = byMaterial(cards);
  const [detailNumber, setDetailNumber] = useState<number | null>(null);
  // Looked up in the latest data, so the sheet follows the refresh and closes once the material has been picked.
  const detail = materials.find((m) => m.materialNumber === detailNumber);

  return (
    <>
      <FlatList
        style={styles.list}
        data={materials}
        keyExtractor={(m) => String(m.materialNumber)}
        refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} />}
        contentContainerStyle={styles.content}
        ListEmptyComponent={empty}
        renderItem={({ item }) => (
          <Card style={styles.card}>
            <ProgressFill percent={percentOf(item.done, item.boxes)} />
            <View style={styles.head}>
              <Text style={styles.materialNumber}>{item.materialNumber}</Text>
              <Text style={styles.total}>
                {item.done}/{item.boxes} <Text style={styles.totalUnit}>boxes</Text>
              </Text>
            </View>
            <Text style={styles.description}>{item.description}</Text>
            <Text style={styles.percent}>
              {percentOf(item.done, item.boxes)}% done <Text style={styles.percentDetail}>({item.done}/{item.boxes} boxes)</Text>
            </Text>

            <View style={styles.tableHead}>
              <Text style={[styles.headCell, styles.colLocation]}>LOCATION{item.rows.filter((r) => r.doneBoxes < r.boxes).length > 1 ? ` (${item.rows.filter((r) => r.doneBoxes < r.boxes).length})` : ""}</Text>
              <Text style={[styles.headCell, styles.colPkm]}>PKM</Text>
              <Text style={[styles.headCell, styles.colQty]}>BOXES</Text>
            </View>
            {item.rows.filter((r) => r.doneBoxes < r.boxes).map((row) => (
              <View key={row.key} style={[styles.row, row.doneBoxes >= row.boxes && styles.rowDone]}>
                <View style={styles.line}>
                  <Text style={[styles.location, styles.colLocation]}>{row.doneBoxes >= row.boxes ? "✓ " : ""}{row.locationCode}</Text>
                  <Text style={[styles.pkm, styles.colPkm]}>{row.mfgMonthLabel}</Text>
                  <Text style={[styles.qty, styles.colQty]}>{row.boxes}</Text>
                </View>
                {row.doneBoxes > 0 && row.doneBoxes < row.boxes ? <Text style={styles.meta}>{row.doneBoxes} of {row.boxes} done</Text> : null}
                {row.warehouseCode ? <Text style={styles.meta}>Warehouse {row.warehouseCode}</Text> : null}
                {row.onVehicleBoxes > 0 ? (
                  <Text style={styles.warning}>GIT: {row.onVehicleBoxes} box(es) may still be on the inward vehicle</Text>
                ) : null}
              </View>
            ))}

            <View style={styles.footer}>
              {item.vehicles.length > INLINE_VEHICLES ? (
                <TouchableOpacity onPress={() => setDetailNumber(item.materialNumber)} hitSlop={10} accessibilityRole="button">
                  <Text style={styles.more}>{item.vehicles.length} deliveries - tap to view vehicles and quantity</Text>
                </TouchableOpacity>
              ) : (
                item.vehicles.map((v) => <VehicleRow key={`${v.kind}-${v.name}`} vehicle={v} />)
              )}
            </View>
          </Card>
        )}
      />
      <FullScreenModal visible={!!detail} title={detail ? String(detail.materialNumber) : ""} onClose={() => setDetailNumber(null)}>
        {detail ? (
          <ScrollView style={styles.list} contentContainerStyle={styles.content}>
            <Text style={styles.description}>{detail.description}</Text>
            <Text style={styles.meta}>{detail.boxes} boxes</Text>
            {detail.vehicles.map((v) => (
              <View key={`${v.kind}-${v.name}`} style={styles.detailBlock}>
                <ProgressFill percent={percentOf(v.doneBoxes, v.boxes)} />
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
    </>
  );
}

const styles = themed(() => ({
  list: { flex: 1 },
  content: { paddingTop: spacing.md, paddingBottom: spacing.xxl },
  card: { marginBottom: spacing.md, overflow: "hidden" },
  percent: { ...typography.caption, color: colors.successText, fontWeight: "800", marginTop: spacing.xs },
  percentDetail: { color: colors.textSecondary, fontWeight: "500" },
  rowDone: { backgroundColor: colors.successSoft },
  head: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", gap: spacing.md },
  materialNumber: { ...typography.title, color: colors.primaryLink },
  total: { ...typography.title, color: colors.textPrimary },
  totalUnit: { ...typography.caption, color: colors.textSecondary },
  description: { ...typography.subtitle, color: colors.textPrimary, marginTop: spacing.xs },
  tableHead: { flexDirection: "row", marginTop: spacing.md, paddingBottom: spacing.xs, borderBottomWidth: 1, borderBottomColor: colors.border },
  headCell: { ...typography.caption, color: colors.textMuted },
  row: { paddingVertical: spacing.sm, borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: colors.border },
  line: { flexDirection: "row", alignItems: "center" },
  colLocation: { flex: 1.3 },
  colPkm: { flex: 1.2 },
  colQty: { flex: 0.8, textAlign: "right" },
  location: { ...typography.subtitle, color: colors.textPrimary },
  pkm: { ...typography.caption, color: colors.textSecondary },
  qty: { ...typography.subtitle, color: colors.textPrimary },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  warning: {
    ...typography.caption,
    color: colors.warningText,
    backgroundColor: colors.warningSoft,
    borderRadius: radius.md,
    padding: spacing.xs,
    marginTop: spacing.xs,
  },
  footer: { marginTop: spacing.sm },
  vehicle: { flexDirection: "row", justifyContent: "space-between", gap: spacing.md, marginTop: spacing.xs },
  vehicleName: { ...typography.caption, color: colors.textPrimary, flex: 1, fontWeight: "700" },
  vehicleKind: { color: colors.textMuted, fontWeight: "400" },
  destination: { ...typography.caption, color: colors.textPrimary, fontWeight: "700", marginTop: 2 },
  vehicleQty: { ...typography.caption, color: colors.textPrimary, fontWeight: "700" },
  more: { ...typography.caption, color: colors.primaryLink, fontWeight: "700" },
  detailBlock: { overflow: "hidden", borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md, marginTop: spacing.md },
}));
