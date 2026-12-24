import { useFocusEffect, useRouter } from "expo-router";
import { useCallback, useEffect, useRef, useState } from "react";
import { Alert, FlatList, RefreshControl, Text, TouchableOpacity, View } from "react-native";
import { getPendingInward, initiateInward } from "../api/endpoints";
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
import { StatusBadge, type BadgeTone } from "../components/ui/StatusBadge";
import { colors, spacing, typography, themed } from "../theme";
import { InwardPriority, type PendingInwardDto } from "../types/api";
import { formatDateTime } from "../utils/status";

function priorityBadge(priority: InwardPriority): { label: string; tone: BadgeTone } {
  switch (priority) {
    case InwardPriority.Priority:
      return { label: "Priority", tone: "danger" };
    case InwardPriority.Possible:
      return { label: "Possible priority", tone: "warning" };
    default:
      return { label: "Normal", tone: "info" };
  }
}

/** Pending Inward: GRNs that are uploaded but not unloaded yet (mirrors the web page /pending-inward). Nothing is in stock until
 * Initiate Unloading; priority trucks (pull-outs waiting for their stock) are listed first. */
export default function PendingInwardScreen() {
  const { token, permissions } = useAuth();
  const router = useRouter();
  const canInitiate = permissions.includes("Inward.InitiateUnloading");
  const canPutaway = permissions.includes("Inward.AssignPkm") || permissions.includes("Inward.Confirm");
  const [search, setSearch] = useState("");
  const [items, setItems] = useState<PendingInwardDto[]>([]);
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
        setItems(await getPendingInward(token, search.trim() || undefined));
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

  const runInitiate = async (item: PendingInwardDto) => {
    if (!token) return;
    setBusyId(item.id);
    setError(null);
    setNotice(null);
    try {
      const result = await initiateInward(token, item.id);
      const placed = result.lines.reduce((sum, l) => sum + l.allocatedQuantityBoxes, 0);
      setNotice(`Unloading started for ${result.referenceNumber}: ${placed.toLocaleString()} box(es) have put-away locations and show as GIT-IN until put away.`);
      await load(true);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Initiate Unloading failed.");
      await load(true);
    } finally {
      setBusyId(null);
    }
  };

  const confirmInitiate = (item: PendingInwardDto) =>
    Alert.alert(
      "Initiate Unloading?",
      `${item.referenceNumber}: put-away locations are given now and the ${item.totalBoxes.toLocaleString()} box(es) are added to stock (GIT-IN until put away).`,
      [
        { text: "Cancel", style: "cancel" },
        { text: "Yes, start", onPress: () => void runInitiate(item) },
      ],
    );

  return (
    <Screen padded>
      <View style={styles.introRow}>
        <View style={{ flex: 1 }}>
          <Text style={styles.eyebrow}>TRUCKS WAITING TO UNLOAD</Text>
          <Text style={styles.introText}>Pending Inward</Text>
        </View>
        <RefreshButton onPress={() => load(true)} refreshing={isRefreshing} />
      </View>
      <View style={styles.countPill}>
        <Text style={styles.countText}>{items.length} pending GRN{items.length === 1 ? "" : "s"}</Text>
      </View>
      <SearchField placeholder="Search reference, vehicle, LR, material" value={search} onChangeText={setSearch} />
      {error ? <ErrorBanner message={error} onRetry={() => load(true)} /> : null}
      {notice ? (
        <Card style={styles.notice}>
          <Text style={styles.noticeText}>{notice}</Text>
          {canPutaway ? (
            <TouchableOpacity onPress={() => router.push("/picker-putaway-queue")} accessibilityRole="link">
              <Text style={styles.link}>Go to Put-away</Text>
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
            const badge = priorityBadge(item.priority);
            const open = expanded.includes(item.id);
            return (
              <Card style={item.priority === InwardPriority.Priority ? { ...styles.card, ...styles.cardPriority } : styles.card}>
                <TouchableOpacity onPress={() => toggle(item.id)} accessibilityRole="button" accessibilityLabel={open ? "Hide lines" : "Show lines"}>
                  <View style={styles.cardHeader}>
                    <View style={styles.referenceWrap}>
                      <View style={styles.iconBox}><AppIcon name="bus-outline" size={17} color={colors.primary} /></View>
                      <Text style={styles.reference} numberOfLines={1}>{item.referenceNumber}</Text>
                    </View>
                    <StatusBadge label={badge.label} tone={badge.tone} />
                  </View>
                  <IdTiles items={[{ label: "Vehicle No.", value: item.vehicleNumber }, { label: "LR No.", value: item.lrNumber }]} />
                  <Text style={styles.meta}>
                    {formatDateTime(item.createdAt)} · {item.lineCount} lines · {item.totalBoxes.toLocaleString()} boxes{item.isPkmless ? " · No PKM" : ""}
                  </Text>
                  {item.receivedFrom ? <Text style={styles.meta}>From {item.receivedFrom}</Text> : null}
                  {item.neededBy.slice(0, 3).map((p) => (
                    <Text key={p.id} style={styles.needed}>
                      Needed by {p.referenceNumber} · {p.vehicleNumber ?? "no vehicle"}{p.destination ? ` → ${p.destination}` : ""} · {p.shortBoxes.toLocaleString()} short
                    </Text>
                  ))}
                  {item.neededBy.length > 3 ? <Text style={styles.needed}>+{item.neededBy.length - 3} more</Text> : null}
                  <Text style={styles.toggle}>{open ? "Hide lines ▲" : "Show lines ▼"}</Text>
                </TouchableOpacity>
                {open
                  ? item.lines.map((line, index) => (
                      <View key={`${line.materialNumber}-${index}`} style={styles.line}>
                        <View style={{ flex: 1 }}>
                          <Text style={styles.lineTitle}>{line.materialNumber} · {line.mfgMonthLabel}</Text>
                          <Text style={styles.lineSub} numberOfLines={1}>{line.materialDescription}</Text>
                        </View>
                        <Text style={styles.lineQty}>{line.quantityBoxes.toLocaleString()}</Text>
                        {line.isShortForPullout ? <StatusBadge label="Needed" tone="danger" variant="soft" /> : null}
                      </View>
                    ))
                  : null}
                {canInitiate ? (
                  <Button
                    title="Initiate Unloading"
                    onPress={() => confirmInitiate(item)}
                    loading={busyId === item.id}
                    disabled={busyId !== null}
                    style={styles.action}
                  />
                ) : null}
              </Card>
            );
          }}
          ListEmptyComponent={error ? null : <EmptyState icon="checkmark-circle-outline" title="No pending inward" subtitle="Every uploaded GRN has been initiated." />}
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
  cardPriority: { borderColor: colors.danger, borderWidth: 1.5 },
  cardHeader: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", gap: spacing.sm },
  referenceWrap: { flex: 1, flexDirection: "row", alignItems: "center" },
  iconBox: { width: 32, height: 32, borderRadius: 10, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center", marginRight: spacing.sm },
  reference: { ...typography.subtitle, color: colors.textPrimary, flex: 1 },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: spacing.xs },
  needed: { ...typography.caption, color: colors.dangerText, fontWeight: "700", marginTop: spacing.xs },
  toggle: { ...typography.caption, color: colors.primaryLink, fontWeight: "700", marginTop: spacing.sm },
  line: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingVertical: spacing.xs, borderTopWidth: 1, borderTopColor: colors.border, marginTop: spacing.xs },
  lineTitle: { ...typography.bodyStrong, color: colors.textPrimary },
  lineSub: { ...typography.caption, color: colors.textSecondary },
  lineQty: { ...typography.bodyStrong, color: colors.textPrimary },
  action: { marginTop: spacing.md },
}));
