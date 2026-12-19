import { useFocusEffect, useRouter } from "expo-router";
import { useCallback, useEffect, useRef, useState } from "react";
import { ActivityIndicator, FlatList, RefreshControl, Text, TouchableOpacity, View } from "react-native";
import { getPickerPutawayBrands, getPickerPutawayQueue } from "../api/endpoints";
import { useAuth } from "../auth/AuthContext";
import { Card } from "../components/ui/Card";
import { AppIcon } from "../components/ui/AppIcon";
import { EmptyState } from "../components/ui/EmptyState";
import { ErrorBanner } from "../components/ui/ErrorBanner";
import { RefreshButton } from "../components/ui/RefreshButton";
import { SkeletonList } from "../components/ui/Skeleton";
import { Screen } from "../components/ui/Screen";
import { SearchField } from "../components/ui/SearchField";
import { StatusBadge } from "../components/ui/StatusBadge";
import { colors, spacing, typography, themed } from "../theme";
import type { InwardHistoryDto } from "../types/api";
import { IdTiles } from "../components/IdTiles";
import { allocationStatusLabel, allocationStatusTone, formatDateTime } from "../utils/status";

function allSubmitted(item: InwardHistoryDto): boolean {
  return item.locationCount > 0 && item.submittedLocationCount >= item.locationCount;
}

function submissionTone(item: InwardHistoryDto): "success" | "warning" | "danger" {
  if (allSubmitted(item)) return "success";
  return item.submittedLocationCount > 0 ? "warning" : "danger";
}

function submissionLabel(item: InwardHistoryDto): string {
  if (item.locationCount === 0) return "No locations";
  return allSubmitted(item) ? "All submitted" : `${item.submittedLocationCount} of ${item.locationCount} submitted`;
}

const PAGE_SIZE = 20;

/** "945 / 947 boxes": good boxes put away over the inbound quantity, so boxes recorded as damage / shortage / mismatch are visible as the gap. */
function boxesSummary(item: InwardHistoryDto): string {
  const inbound = item.inboundBoxes ?? 0;
  const showInbound = inbound > 0 && (inbound !== item.totalQuantityBoxes || (item.recordedBoxes ?? 0) > 0);
  return showInbound ? `${item.totalQuantityBoxes} / ${inbound} boxes` : `${item.totalQuantityBoxes} boxes`;
}

function recordedSummary(item: InwardHistoryDto): string | null {
  const parts: string[] = [];
  if ((item.recordedBoxes ?? 0) > 0) parts.push(`${item.recordedBoxes} damaged / short / mismatch`);
  if ((item.excessBoxes ?? 0) > 0) parts.push(`+${item.excessBoxes} excess`);
  return parts.length > 0 ? parts.join(" · ") : null;
}

export default function PickerPutawayQueueScreen() {
  const { token } = useAuth();
  const router = useRouter();
  const [search, setSearch] = useState("");
  const [items, setItems] = useState<InwardHistoryDto[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [totalBoxes, setTotalBoxes] = useState(0);
  const [hasNextPage, setHasNextPage] = useState(false);
  const [isLoading, setIsLoading] = useState(true);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [isLoadingMore, setIsLoadingMore] = useState(false);
  const pageRef = useRef(1);
  const [brands, setBrands] = useState<string[]>([]);
  const [selectedBrands, setSelectedBrands] = useState<string[]>([]);

  const toggleBrand = (brand: string) =>
    setSelectedBrands((prev) => (prev.includes(brand) ? prev.filter((b) => b !== brand) : [...prev, brand]));

  const loadRef = useRef<(refreshing?: boolean) => Promise<void>>(async () => {});

  const load = useCallback(
    async (refreshing = false) => {
      if (!token) return;
      pageRef.current = 1;
      if (refreshing) setIsRefreshing(true);
      else setIsLoading(true);
      try {
        setError(null);
        const page = await getPickerPutawayQueue(token, { search: search.trim() || undefined, brands: selectedBrands, pageNumber: 1, pageSize: PAGE_SIZE });
        // Only brands that have a GRN waiting; refreshed with every load so a finished brand drops off.
        getPickerPutawayBrands(token).then((list) => {
          setBrands(list);
          setSelectedBrands((prev) => (prev.every((b) => list.includes(b)) ? prev : prev.filter((b) => list.includes(b))));
        }).catch(() => {});
        setItems(page.items);
        setTotalCount(page.totalCount);
        setTotalBoxes(page.totalBoxes ?? 0);
        setHasNextPage(page.hasNextPage);
      } catch (e) {
        setError(e instanceof Error ? e.message : "Could not load. Check your connection and try again.");
      } finally {
        if (refreshing) setIsRefreshing(false);
        else setIsLoading(false);
      }
    },
    [token, search, selectedBrands],
  );

  loadRef.current = load;

  const loadMore = useCallback(async () => {
    if (!token || isLoadingMore || !hasNextPage) return;
    setIsLoadingMore(true);
    try {
      setError(null);
      const nextPage = pageRef.current + 1;
      const page = await getPickerPutawayQueue(token, { search: search.trim() || undefined, brands: selectedBrands, pageNumber: nextPage, pageSize: PAGE_SIZE });
      pageRef.current = nextPage;
      setItems((prev) => [...prev, ...page.items]);
      setHasNextPage(page.hasNextPage);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load. Check your connection and try again.");
    } finally {
      setIsLoadingMore(false);
    }
  }, [token, search, selectedBrands, isLoadingMore, hasNextPage]);

  useEffect(() => {
    const timer = setTimeout(() => load(), 300);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [search, token, selectedBrands]);

  // Re-pull when returning from a GRN's detail screen, since a put-away placed there changes this list's counts.
  // The search effect above already loads on first open; only reload when returning to the list (e.g. from a detail screen).
  const firstFocus = useRef(true);
  useFocusEffect(
    useCallback(() => {
      if (firstFocus.current) {
        firstFocus.current = false;
        return;
      }
      // Through the ref so the brand filter / search chosen before opening the GRN is still applied on return.
      void loadRef.current(true);
    }, [token]),
  );

  return (
    <Screen padded>
      <View style={styles.introRow}>
        <View>
          <Text style={styles.eyebrow}>FLOOR TASKS</Text>
          <Text style={styles.introText}>Put-away queue</Text>
        </View>
        <View style={styles.introActions}>
          <RefreshButton onPress={() => load(true)} refreshing={isRefreshing} />
        </View>
      </View>
      <View style={styles.countPill}><Text style={styles.countText}>{totalCount} {totalCount === 1 ? "record" : "records"} · {totalBoxes.toLocaleString()} boxes</Text></View>
      {brands.length > 0 ? (
        <View style={styles.brandWrap}>
          <View style={styles.brandRow}>
            <Text style={styles.brandLabel}>Brand</Text>
            {brands.map((b) => {
              const on = selectedBrands.includes(b);
              return (
                <TouchableOpacity key={b} onPress={() => toggleBrand(b)} accessibilityRole="button" accessibilityState={{ selected: on }}
                  style={[styles.brandChip, on && styles.brandChipOn]}>
                  <Text style={[styles.brandChipText, on && styles.brandChipTextOn]}>{b}</Text>
                </TouchableOpacity>
              );
            })}
            {selectedBrands.length > 0 ? (
              <TouchableOpacity onPress={() => setSelectedBrands([])}><Text style={styles.brandClear}>Clear</Text></TouchableOpacity>
            ) : null}
          </View>
        </View>
      ) : null}

      <SearchField placeholder="Search reference, vehicle, LR, material" value={search} onChangeText={setSearch} />
      {error ? <ErrorBanner message={error} onRetry={() => load(true)} /> : null}
      {isLoading ? (
        <SkeletonList />
      ) : (
        <FlatList
          data={items}
          keyExtractor={(item) => String(item.id)}
          refreshControl={<RefreshControl refreshing={isRefreshing} onRefresh={() => load(true)} tintColor={colors.primary} />}
          contentContainerStyle={{ paddingBottom: 24 }}
          onEndReachedThreshold={0.4}
          onEndReached={loadMore}
          ListFooterComponent={isLoadingMore ? <ActivityIndicator style={{ marginVertical: spacing.lg }} color={colors.primary} /> : null}
          renderItem={({ item }) => (
            <Card onPress={() => router.push(`/picker-putaway/${item.id}`)} style={styles.card}>
              <View style={styles.cardHeader}>
                <View style={styles.referenceWrap}>
                  <View style={styles.iconBox}><AppIcon name="location-outline" size={17} color={colors.primary} /></View>
                  <Text style={styles.reference} numberOfLines={1}>{item.referenceNumber}</Text>
                </View>
                <StatusBadge label={allocationStatusLabel(item.status)} tone={allocationStatusTone(item.status)} />
              </View>
              <View style={styles.progressRow}>
                <StatusBadge label={submissionLabel(item)} tone={submissionTone(item)} />
                <Text style={styles.boxes}>{boxesSummary(item)}</Text>
              </View>
              {recordedSummary(item) && <Text style={styles.recorded}>{recordedSummary(item)}</Text>}
              <IdTiles items={[{ label: "Vehicle No.", value: item.vehicleNumber }, { label: "LR No.", value: item.lrNumber }]} />
              <Text style={styles.meta}>{formatDateTime(item.createdAt)} · {item.lineCount} lines</Text>
            </Card>
          )}
          ListEmptyComponent={error ? null : <EmptyState icon="checkmark-circle-outline" title="Nothing waiting" subtitle="No GRN is waiting for put-away." />}
        />
      )}
    </Screen>
  );
}

const styles = themed(() => ({
  introRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginBottom: spacing.md },
  introActions: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  eyebrow: { ...typography.label, fontSize: 10, color: colors.primaryLink, letterSpacing: 0.8 },
  introText: { ...typography.title, color: colors.textPrimary, marginTop: 2 },
  countPill: { alignSelf: "flex-start", marginBottom: spacing.sm, minWidth: 38, height: 32, paddingHorizontal: 12, borderRadius: 16, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center" },
  countText: { ...typography.bodyStrong, color: colors.primaryText },
  brandWrap: { marginBottom: spacing.sm },
  brandRow: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", gap: 6 },
  brandLabel: { ...typography.caption, color: colors.textSecondary, marginRight: spacing.xs },
  brandChip: { paddingHorizontal: 10, paddingVertical: 4, borderRadius: 14, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface },
  brandChipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  brandChipText: { ...typography.caption, color: colors.textPrimary, fontWeight: "700" },
  brandChipTextOn: { color: "#fff" },
  brandClear: { ...typography.caption, color: colors.primaryLink, fontWeight: "700", paddingHorizontal: spacing.sm },
  card: { marginBottom: spacing.sm, padding: spacing.md },
  cardHeader: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", gap: spacing.sm },
  referenceWrap: { flex: 1, flexDirection: "row", alignItems: "center" },
  iconBox: { width: 32, height: 32, borderRadius: 10, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center", marginRight: spacing.sm },
  reference: { ...typography.subtitle, color: colors.textPrimary, flex: 1 },
  progressRow: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", marginTop: spacing.sm, paddingLeft: 40 },
  boxes: { ...typography.caption, color: colors.textPrimary, fontWeight: "800" },
  recorded: { ...typography.caption, color: colors.warningText, marginTop: spacing.xs },
  meta: { ...typography.caption, color: colors.textSecondary, marginTop: spacing.sm, paddingLeft: 40 },
}));
