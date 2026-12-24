import { useFocusEffect, useRouter } from "expo-router";
import { useCallback, useEffect, useRef, useState } from "react";
import { Alert, FlatList, RefreshControl, Text, TouchableOpacity, View } from "react-native";
import { getPendingPullouts, initiatePullout } from "../api/endpoints";
import { useAuth } from "../auth/AuthContext";
import { AppIcon } from "../components/ui/AppIcon";
import { Button } from "../components/ui/Button";
import { Card } from "../components/ui/Card";
import { EmptyState } from "../components/ui/EmptyState";
import { ErrorBanner } from "../components/ui/ErrorBanner";
import { IdTiles } from "../components/IdTiles";
import { RefreshButton } from "../components/ui/RefreshButton";
import { Screen } from "../components/ui/Screen";
import { SearchField } from "../components/ui/SearchField";
import { SkeletonList } from "../components/ui/Skeleton";
import { StatusBadge } from "../components/ui/StatusBadge";
import { colors, spacing, typography, themed } from "../theme";
import type { PendingPulloutDto } from "../types/api";
import { formatDateTime } from "../utils/status";

/** Pending Pull-out: pull-outs that are uploaded but not started (mirrors the web page /pending-pullout). No stock is taken until
 * Initiate Loading; a short line shows which pending truck brings its stock. */
export default function PendingPulloutScreen() {
  const { token, permissions } = useAuth();
  const router = useRouter();
  const canInitiate = permissions.includes("Pullout.InitiateLoading");
  const canPick = permissions.includes("Pullout.Pick") || permissions.includes("Pullout.Confirm");
  const [search, setSearch] = useState("");
  const [items, setItems] = useState<PendingPulloutDto[]>([]);
  const [expanded, setExpanded] = useState<number[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [busyId, setBusyId] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(
    async (refreshing = false) => {
      if (!token) return;
      if (refreshing) setIsRefreshing(true);
      else setIsLoading(true);
      try {
        setError(null);
        setItems(await getPendingPullouts(token, search.trim() || undefined));
      } catch (e) {
        setError(e instanceof Error ? e.message : "Could not load. Check your connection and try again.");
      } finally {
        if (refreshing) setIsRefreshing(false);
        else setIsLoading(false);
      }
    },
    [token, search],
  );

  useEffect(() => {
    const timer = setTimeout(() => load(), 300);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search, token]);

  const firstFocus = useRef(true);
  useFocusEffect(
    useCallback(() => {
      if (firstFocus.current) {
        firstFocus.current = false;
        return;
      }
      void load(true);
    }, [load]),
  );

  const toggle = (id: number) => setExpanded((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]));

  const runInitiate = async (item: PendingPulloutDto) => {
    if (!token) return;
    setBusyId(item.id);
    setError(null);
    setNotice(null);
    try {
      const result = await initiatePullout(token, item.id);
      const picked = result.lines.reduce((sum, l) => sum + l.pickedQuantityBoxes, 0);
      const requested = result.lines.reduce((sum, l) => sum + l.requestedQuantityBoxes, 0);
      setNotice(`Loading started for ${result.referenceNumber}: ${picked.toLocaleString()} of ${requested.toLocaleString()} box(es) have picks and show as GIT-OUT until picked.`);
      await load(true);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Initiate Loading failed.");
      await load(true);
    } finally {
      setBusyId(null);
    }
  };

  const confirmInitiate = (item: PendingPulloutDto) =>
    Alert.alert(
      "Initiate Loading?",
      `${item.referenceNumber}: picks are given now (oldest PKM first) and the boxes are taken from stock (GIT-OUT until picked).` +
        (item.shortBoxes > 0 ? ` ${item.shortBoxes.toLocaleString()} box(es) are short today and will not get a pick.` : ""),
      [
        { text: "Cancel", style: "cancel" },
        { text: "Yes, start", onPress: () => void runInitiate(item) },
      ],
    );

  return (
    <Screen padded>
      <View style={styles.introRow}>
        <View style={{ flex: 1 }}>
          <Text style={styles.eyebrow}>ORDERS WAITING TO LOAD</Text>
          <Text style={styles.introText}>Pending Pull-out</Text>
        </View>
        <RefreshButton onPress={() => load(true)} refreshing={isRefreshing} />
      </View>
      <View style={styles.countPill}>
        <Text style={styles.countText}>{items.length} pending pull-out{items.length === 1 ? "" : "s"}</Text>
      </View>
      <SearchField placeholder="Search reference, vehicle, destination, material" value={search} onChangeText={setSearch} />
      {error ? <ErrorBanner message={error} onRetry={() => load(true)} /> : null}
      {notice ? (
        <Card style={styles.notice}>
          <Text style={styles.noticeText}>{notice}</Text>
          {canPick ? (
            <TouchableOpacity onPress={() => router.push("/pullout-queue")} accessibilityRole="link">
              <Text style={styles.link}>Go to Pick-list</Text>
            </TouchableOpacity>
          ) : null}
        </Card>
      ) : null}
      {isLoading ? (
        <SkeletonList />
      ) : (
        <FlatList
          data={items}
          keyExtractor={(item) => String(item.id)}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={() => load(true)} tintColor={colors.primary} />}
          contentContainerStyle={{ paddingBottom: 24 }}
          renderItem={({ item }) => {
            const open = expanded.includes(item.id);
            const trucks = item.lines.flatMap((l) => l.trucks).filter((t, i, all) => all.findIndex((x) => x.id === t.id) === i);
            return (
              <Card style={styles.card}>
                <TouchableOpacity onPress={() => toggle(item.id)} accessibilityRole="button" accessibilityLabel={open ? "Hide lines" : "Show lines"}>
                  <View style={styles.cardHeader}>
                    <View style={styles.referenceWrap}>
                      <View style={styles.iconBox}><AppIcon name="car-outline" size={17} color={colors.primary} /></View>
                      <Text style={styles.reference} numberOfLines={1}>{item.referenceNumber}</Text>
                    </View>
                    {item.shortBoxes > 0
                      ? <StatusBadge label={`${item.shortBoxes.toLocaleString()} short`} tone="warning" />
                      : <StatusBadge label="In stock" tone="success" />}
                  </View>
                  <IdTiles items={[{ label: "Vehicle No.", value: item.vehicleNumber }, { label: "Indent", value: item.clientIndentNumber }]} />
                  <Text style={styles.meta}>
                    {formatDateTime(item.createdAt)} · {item.lineCount} lines · {item.totalBoxes.toLocaleString()} boxes
                  </Text>
                  {item.destinations.length > 0 ? <Text style={styles.meta}>To {item.destinations.join(", ")}</Text> : null}
                  {trucks.length > 0 ? (
                    <>
                      {trucks.slice(0, 3).map((t) => (
                        <Text key={t.id} style={styles.waiting}>
                          Waiting for truck {t.referenceNumber} · {t.vehicleNumber ?? "no vehicle"} · LR {t.lrNumber ?? "-"}{t.isPending ? "" : " · unloading"}
                        </Text>
                      ))}
                      {trucks.length > 3 ? <Text style={styles.waiting}>+{trucks.length - 3} more</Text> : null}
                    </>
                  ) : null}
                  <Text style={styles.toggle}>{open ? "Hide lines ▲" : "Show lines ▼"}</Text>
                </TouchableOpacity>
                {open
                  ? item.lines.map((line, index) => (
                      <View key={`${line.materialNumber}-${index}`} style={styles.line}>
                        <View style={{ flex: 1 }}>
                          <Text style={styles.lineTitle}>{line.materialNumber}{line.plantName ? ` · ${line.plantName}` : ""}</Text>
                          <Text style={styles.lineSub} numberOfLines={1}>{line.materialDescription}</Text>
                          {line.trucks.map((t) => (
                            <Text key={t.id} style={styles.lineWaiting}>Truck {t.referenceNumber} · {t.vehicleNumber ?? "no vehicle"} · LR {t.lrNumber ?? "-"}</Text>
                          ))}
                        </View>
                        <Text style={styles.lineQty}>{line.requestedBoxes.toLocaleString()}</Text>
                        {line.shortBoxes > 0 ? <StatusBadge label={`${line.shortBoxes.toLocaleString()} short`} tone="warning" variant="soft" /> : null}
                      </View>
                    ))
                  : null}
                {canInitiate ? (
                  <Button
                    title="Initiate Loading"
                    onPress={() => confirmInitiate(item)}
                    loading={busyId === item.id}
                    disabled={busyId !== null}
                    style={styles.action}
                  />
                ) : null}
              </Card>
            );
          }}
          ListEmptyComponent={error ? null : <EmptyState icon="checkmark-circle-outline" title="No pending pull-out" subtitle="Every uploaded pull-out has been initiated." />}
        />
      )}
    </Screen>
  );
}

const styles = themed(() => ({
  introRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginBottom: spacing.md },
  eyebrow: { ...typography.label, fontSize: 10, color: colors.primaryLink, letterSpacing: 0.8 },
  introText: { ...typography.title, color: colors.textPrimary, marginTop: 2 },
  countPill: { alignSelf: "flex-start", marginBottom: spacing.sm, height: 32, paddingHorizontal: 12, borderRadius: 16, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center" },
  countText: { ...typography.bodyStrong, color: colors.primaryText },
  notice: { marginBottom: spacing.sm, padding: spacing.md, backgroundColor: colors.successSoft },
  noticeText: { ...typography.body, color: colors.successText },
  link: { ...typography.bodyStrong, color: colors.primaryLink, marginTop: spacing.xs },
  card: { marginBottom: spacing.sm, padding: spacing.md },
  cardHeader: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", gap: spacing.sm },
  referenceWrap: { flex: 1, flexDirection: "row", alignItems: "center" },
  iconBox: { width: 32, height: 32, borderRadius: 10, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center", marginRight: spacing.sm },
  reference: { ...typography.subtitle, color: colors.textPrimary, flex: 1 },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: spacing.xs },
  waiting: { ...typography.caption, color: colors.warningText, fontWeight: "700", marginTop: spacing.xs },
  toggle: { ...typography.caption, color: colors.primaryLink, fontWeight: "700", marginTop: spacing.sm },
  line: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingVertical: spacing.xs, borderTopWidth: 1, borderTopColor: colors.border, marginTop: spacing.xs },
  lineTitle: { ...typography.bodyStrong, color: colors.textPrimary },
  lineSub: { ...typography.caption, color: colors.textSecondary },
  lineWaiting: { ...typography.caption, color: colors.warningText },
  lineQty: { ...typography.bodyStrong, color: colors.textPrimary },
  action: { marginTop: spacing.md },
}));
