import { useCallback, useEffect, useRef, useState } from "react";
import { ActivityIndicator, RefreshControl, ScrollView, StyleSheet, Text, TouchableOpacity, View } from "react-native";
import { getProductivityAnalysis, getProductivityMaterials, getProductivityOrders, type ProductivityFilter } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { BottomSheet } from "../../components/ui/BottomSheet";
import { Button } from "../../components/ui/Button";
import { Card } from "../../components/ui/Card";
import { DateField, formatDate } from "../../components/ui/DateField";
import { PieChart, topSlices } from "../../components/ui/PieChart";
import { Screen } from "../../components/ui/Screen";
import { SkeletonList } from "../../components/ui/Skeleton";
import { colors, radius, spacing, typography } from "../../theme";
import type {
  DurationDto, ProductivityAnalysisDto, ProductivityBreakdownDto, ProductivityDirection, ProductivityMaterialsDto,
  ProductivityOrderDto, ProductivityOrderFilter,
} from "../../types/api";

/** "45m", "3h 20m", "2d 4h" - the same wording as the web screen. */
function duration(minutes: number | null | undefined): string {
  if (minutes === null || minutes === undefined) return "-";
  if (minutes > 0 && minutes < 1) return `${Math.max(1, Math.round(minutes * 60))}s`;
  const total = Math.round(minutes);
  if (total < 60) return `${total}m`;
  if (total < 1440) return `${Math.floor(total / 60)}h ${total % 60}m`;
  return `${Math.floor(total / 1440)}d ${Math.floor((total % 1440) / 60)}h`;
}

const boxesText = (value: number) => value.toLocaleString("en-IN", { maximumFractionDigits: 3 });
const ORDER_FILTERS: ProductivityOrderFilter[] = ["Late", "Open", "Completed", "All"];
const SHOWN_ROWS = 10;

function Chips<T extends string | boolean>({ options, value, onChange }: { options: { value: T; label: string }[]; value: T; onChange: (v: T) => void }) {
  return (
    <View style={styles.chips}>
      {options.map((o) => (
        <TouchableOpacity key={String(o.value)} style={[styles.chip, o.value === value && styles.chipOn]} onPress={() => onChange(o.value)}
          accessibilityRole="button" accessibilityState={{ selected: o.value === value }}>
          <Text style={[styles.chipText, o.value === value && styles.chipTextOn]}>{o.label}</Text>
        </TouchableOpacity>
      ))}
    </View>
  );
}

function Figures({ items }: { items: [string, string][] }) {
  return (
    <View style={styles.figures}>
      {items.map(([label, value]) => (
        <View key={label} style={styles.figure}>
          <Text style={styles.meta}>{label}</Text>
          <Text style={styles.strong}>{value}</Text>
        </View>
      ))}
    </View>
  );
}

/** One destination / AOP Code pie with the list underneath; tapping a row shows its materials. */
function Breakdown({ title, data, note }: { title: string; data: ProductivityBreakdownDto; note?: string }) {
  const [all, setAll] = useState(false);
  const [open, setOpen] = useState<string | null>(null);
  return (
    <Card style={styles.card}>
      <Text style={styles.heading}>{title}</Text>
      <Text style={styles.meta}>{boxesText(data.totalBoxes)} boxes</Text>
      <PieChart slices={topSlices(data.slices.map((s) => ({ name: s.name, value: s.boxes })))} />
      {(all ? data.slices : data.slices.slice(0, SHOWN_ROWS)).map((s) => (
        <View key={s.name} style={styles.line}>
          <TouchableOpacity onPress={() => setOpen(open === s.name ? null : s.name)}>
            <View style={styles.between}>
              <Text style={[styles.strong, styles.flex]}>{open === s.name ? "▾ " : "▸ "}{s.name}</Text>
              <Text style={styles.strong}>{boxesText(s.boxes)}</Text>
            </View>
            <Text style={styles.meta}>{s.percent}% · {s.orders} order(s) · {boxesText(s.pendingBoxes)} not completed</Text>
          </TouchableOpacity>
          {open === s.name ? s.topMaterials.slice(0, 25).map((m) => (
            <View key={m.materialNumber} style={styles.material}>
              <Text style={[styles.meta, styles.flex]}>{m.materialNumber} {m.description}</Text>
              <Text style={styles.meta}>{boxesText(m.boxes)}</Text>
            </View>
          )) : null}
        </View>
      ))}
      {data.slices.length > SHOWN_ROWS ? (
        <TouchableOpacity onPress={() => setAll(!all)}><Text style={styles.link}>{all ? "Show fewer" : `Show all ${data.slices.length}`}</Text></TouchableOpacity>
      ) : null}
      {note ? <Text style={styles.meta}>{note}</Text> : null}
    </Card>
  );
}

/** Turnaround from order upload to Unloading / Loading Completed, user by user, with destination and AOP Code figures.
 * Loaded only when this screen is opened; the last 30 days unless other dates are chosen. */
export default function ProductivityScreen() {
  const { token } = useAuth();
  const [direction, setDirection] = useState<ProductivityDirection>("Inward");
  const [from, setFrom] = useState<string | undefined>();
  const [to, setTo] = useState<string | undefined>();
  const [warehouseId, setWarehouseId] = useState<number | undefined>();
  const [user, setUser] = useState<string | undefined>();
  // What the figures on screen were loaded for; the date fields take effect on Apply.
  const [applied, setApplied] = useState<ProductivityFilter>({});
  const [reload, setReload] = useState(0);
  const [working, setWorking] = useState(true);
  const [data, setData] = useState<ProductivityAnalysisDto | null>(null);
  const [orders, setOrders] = useState<ProductivityOrderDto[] | null>(null);
  const [orderTotal, setOrderTotal] = useState(0);
  const [orderPage, setOrderPage] = useState(1);
  const [orderFilter, setOrderFilter] = useState<ProductivityOrderFilter>("Late");
  const [materials, setMaterials] = useState<ProductivityMaterialsDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [sheet, setSheet] = useState<"user" | "warehouse" | null>(null);
  const request = useRef(0);

  const message = (e: unknown) => (e instanceof Error ? e.message : "Unable to load the analysis.");

  const load = useCallback(async () => {
    if (!token) return;
    const mine = ++request.current;
    setLoading(true);
    setError(null);
    setOrders(null);
    setMaterials(null);
    try {
      const analysis = await getProductivityAnalysis(token, direction, applied, user);
      if (mine !== request.current) return;
      setData(analysis);
      setFrom(analysis.from);
      setTo(analysis.to);
      const period = { ...applied, from: analysis.from, to: analysis.to };
      const page = await getProductivityOrders(token, direction, period, user, "Late", 1);
      if (mine !== request.current) return;
      setOrderFilter("Late");
      setOrders(page.items);
      setOrderTotal(page.totalCount);
      setOrderPage(1);
      const breakdown = await getProductivityMaterials(token, period);
      if (mine === request.current) setMaterials(breakdown);
    } catch (e) {
      if (mine === request.current) setError(message(e));
    } finally {
      if (mine === request.current) setLoading(false);
    }
  }, [token, direction, applied, user]);

  useEffect(() => {
    void load();
  }, [load, reload]);

  const showOrders = async (filter: ProductivityOrderFilter, page: number) => {
    if (!token || !data) return;
    const mine = request.current;
    setOrderFilter(filter);
    if (page === 1) setOrders(null);
    try {
      const result = await getProductivityOrders(token, direction, { ...applied, from: data.from, to: data.to }, user, filter, page);
      if (mine !== request.current) return;
      setOrders((current) => (page === 1 ? result.items : [...(current ?? []), ...result.items]));
      setOrderTotal(result.totalCount);
      setOrderPage(page);
    } catch (e) {
      setError(message(e));
    }
  };

  const apply = () => {
    if (from && to && from > to) {
      setError("From date cannot be after To date.");
      return;
    }
    setApplied({ from, to, warehouseId });
    setReload((n) => n + 1);
  };

  const lastThirtyDays = () => {
    setFrom(undefined);
    setTo(undefined);
    setApplied({ warehouseId });
    setReload((n) => n + 1);
  };

  const button = direction === "Inward" ? "Unloading Completed" : "Loading Completed";
  const minutes = (d: DurationDto | null) => (d ? (working ? d.workingMinutes : d.elapsedMinutes) : null);
  const time = (d: DurationDto | null) => duration(minutes(d));
  const percent = (value: number | null) => (value === null ? "-" : `${value}%`);
  const userName = data?.users.find((u) => u.userName === user)?.fullName ?? "All users";
  const warehouseName = data?.warehouses.find((w) => w.id === warehouseId)?.code ?? "All warehouses";

  return (
    <Screen padded>
      <ScrollView contentContainerStyle={styles.content} refreshControl={<RefreshControl refreshing={false} onRefresh={() => void load()} />}>
        <Chips<ProductivityDirection>
          options={[{ value: "Inward", label: "Inward" }, { value: "Outward", label: "Outward" }]}
          value={direction}
          onChange={(v) => {
            if (v === direction) return;
            setUser(undefined);
            setData(null);
            setDirection(v);
          }}
        />
        <View style={styles.dates}>
          <DateField label="From date" value={from} onChange={setFrom} />
          <DateField label="To date" value={to} onChange={setTo} />
        </View>
        <View style={styles.dates}>
          {data && data.warehouses.length > 1 ? (
            <TouchableOpacity style={styles.select} onPress={() => setSheet("warehouse")}><Text style={styles.strong}>{warehouseName} ▾</Text></TouchableOpacity>
          ) : null}
          <TouchableOpacity style={styles.select} onPress={() => setSheet("user")}><Text style={styles.strong}>{userName} ▾</Text></TouchableOpacity>
        </View>
        <View style={styles.dates}>
          <View style={styles.flex}><Button title="Apply" onPress={apply} disabled={loading} /></View>
          <View style={styles.flex}><Button title="Last 30 days" variant="secondary" onPress={lastThirtyDays} disabled={loading} /></View>
        </View>
        <Chips<boolean>
          options={[{ value: true, label: "Working hours" }, { value: false, label: "Elapsed (24x7)" }]}
          value={working}
          onChange={setWorking}
        />
        {error ? <Text style={styles.error}>{error}</Text> : null}

        {!data ? (
          error ? null : <SkeletonList />
        ) : (
          <>
            <Text style={styles.meta}>
              Orders uploaded {formatDate(data.from)} to {formatDate(data.to)} · upload to {button} · target {duration(data.targetMinutes)} working time
            </Text>
            {loading ? <ActivityIndicator color={colors.primary} /> : null}
            <Card style={styles.card}>
              <Figures items={[
                ["Uploaded", String(data.kpis.uploaded)], [button, String(data.kpis.completed)],
                ["Open", String(data.kpis.open)], ["Rejected", String(data.kpis.rejected)],
                ...(data.kpis.notRequired > 0 ? [["Nothing to complete", String(data.kpis.notRequired)] as [string, string]] : []),
                ["Average TAT", time(data.kpis.average)], ["Median TAT", time(data.kpis.median)],
                ["9 of 10 within", time(data.kpis.percentile90)], ["Within target", percent(data.kpis.withinTargetPercent)],
                ["Boxes", boxesText(data.kpis.boxes)], ["Completed boxes", boxesText(data.kpis.completedBoxes)],
              ]} />
            </Card>

            <Card style={styles.card}>
              <Text style={styles.heading}>Where the time goes</Text>
              <PieChart format={duration} slices={data.stages.map((s) => ({ name: s.name, value: working ? s.totalWorkingMinutes : s.totalElapsedMinutes }))} />
              {data.stages.map((s) => (
                <View key={s.name} style={styles.between}><Text style={styles.meta}>{s.name} (average)</Text><Text style={styles.strong}>{time(s.average)}</Text></View>
              ))}
            </Card>

            <Card style={styles.card}>
              <Text style={styles.heading}>Boxes by picker</Text>
              <PieChart slices={topSlices(data.pickers.map((p) => ({ name: p.fullName, value: p.boxes })))} />
            </Card>

            <Text style={styles.section}>Picker productivity</Text>
            {data.pickers.length === 0 ? <Text style={styles.meta}>No submissions in this period.</Text> : null}
            {data.pickers.map((p) => (
              <Card key={p.userName} style={styles.card} onPress={() => setUser(p.userName)}>
                <View style={styles.between}><Text style={styles.heading}>{p.fullName}</Text><Text style={styles.strong}>{p.sharePercent}%</Text></View>
                <Figures items={[
                  ["Orders", String(p.orders)], ["Lines / picks", String(p.items)], ["Boxes", boxesText(p.boxes)],
                  ["Active days", String(p.activeDays)], ["Boxes / day", boxesText(p.boxesPerActiveDay)], ["Avg to submit", time(p.averageResponse)],
                  ["Gap (estimate)", duration(p.typicalGapMinutes)], ["Short / skipped", `${p.shortPicks} / ${p.skippedPicks}`],
                  ["In target", percent(p.withinTargetPercent)],
                ]} />
              </Card>
            ))}

            <Text style={styles.section}>Completed by</Text>
            {data.completers.length === 0 ? <Text style={styles.meta}>Nothing completed or rejected in this period.</Text> : null}
            {data.completers.map((c) => (
              <Card key={c.userName} style={styles.card} onPress={() => setUser(c.userName)}>
                <Text style={styles.heading}>{c.fullName}</Text>
                <Text style={styles.meta}>{c.role}</Text>
                <Figures items={[
                  ["Orders", String(c.orders)], ["Boxes", boxesText(c.boxes)], ["Avg TAT", time(c.averageTat)],
                  ["In target", percent(c.withinTargetPercent)], ["Wait to close", time(c.averageWait)], ["Rejections", String(c.rejections)],
                ]} />
              </Card>
            ))}

            <Text style={styles.section}>Uploaded by</Text>
            {data.uploaders.map((u) => (
              <View key={u.userName} style={styles.between}>
                <Text style={styles.strong}>{u.fullName}</Text>
                <Text style={styles.meta}>{u.uploaded} uploaded · {u.rejected} rejected ({u.rejectedPercent}%)</Text>
              </View>
            ))}

            <Card style={styles.card}>
              <Text style={styles.heading}>Age of open orders</Text>
              {data.aging.map((a) => (
                <View key={a.bucket} style={styles.between}>
                  <Text style={styles.meta}>{a.bucket}</Text>
                  <Text style={styles.strong}>{a.orders} order(s) · {boxesText(a.boxes)} boxes</Text>
                </View>
              ))}
            </Card>

            <Text style={styles.section}>Orders</Text>
            <Chips<ProductivityOrderFilter> options={ORDER_FILTERS.map((f) => ({ value: f, label: f }))} value={orderFilter}
              onChange={(f) => void showOrders(f, 1)} />
            {orders === null ? <ActivityIndicator color={colors.primary} /> : null}
            {orders?.length === 0 ? <Text style={styles.meta}>{orderFilter === "Late" ? "No order is over target in this period." : "No orders in this period."}</Text> : null}
            {orders?.map((o) => (
              <Card key={o.id} style={styles.card}>
                <View style={styles.between}>
                  <Text style={styles.heading}>{o.referenceNumber}</Text>
                  <Text style={[styles.strong, o.withinTarget === false && styles.late]}>{time(o.tat)}{o.withinTarget === false ? " · Late" : ""}</Text>
                </View>
                <Text style={styles.meta}>{o.status} · {boxesText(o.boxes)} boxes · {o.submittedItems}/{o.items} done</Text>
                <Text style={styles.meta}>Uploaded {o.uploadedLocal} by {o.uploadedBy}</Text>
                {o.pickers.length ? <Text style={styles.meta}>Submitted by {o.pickers.join(", ")}</Text> : null}
                {o.completedBy ? <Text style={styles.meta}>Completed by {o.completedBy} · {o.completedLocal}</Text> : null}
              </Card>
            ))}
            {orders && orders.length < orderTotal ? (
              <TouchableOpacity onPress={() => void showOrders(orderFilter, orderPage + 1)}>
                <Text style={styles.link}>Load more ({orders.length} of {orderTotal})</Text>
              </TouchableOpacity>
            ) : null}

            <Text style={styles.section}>Destination and AOP Code</Text>
            <Text style={styles.meta}>Selected period and warehouse; rejected orders left out. The user filter does not apply here.</Text>
            {materials === null ? <ActivityIndicator color={colors.primary} /> : (
              <>
                <Breakdown title="Destination-wise pullout" data={materials.destinations} />
                <Breakdown title="AOP Code-wise inward" data={materials.aopInward}
                  note={materials.unsavedInwardBoxes > 0 ? `${boxesText(materials.unsavedInwardBoxes)} uploaded box(es) have no saved material and are not in this chart.` : undefined} />
                <Breakdown title="AOP Code-wise outward" data={materials.aopOutward} />
              </>
            )}
            <Text style={styles.meta}>
              Times come from actions in the app, not from physical work. Only the latest submission of a location or pick is kept. Holidays are not
              considered. Shift, targets and the Excel export are on the web app.
            </Text>
          </>
        )}
      </ScrollView>

      <BottomSheet visible={sheet !== null} title={sheet === "warehouse" ? "Warehouse" : "User"} onClose={() => setSheet(null)}>
        <ScrollView>
          {(sheet === "warehouse"
            ? [{ key: "", label: "All warehouses" }, ...(data?.warehouses ?? []).map((w) => ({ key: String(w.id), label: w.code }))]
            : [{ key: "", label: "All users" }, ...(data?.users ?? []).map((u) => ({ key: u.userName, label: u.fullName }))]
          ).map((option) => (
            <TouchableOpacity
              key={option.key}
              style={styles.option}
              onPress={() => {
                // The user applies at once; the warehouse with Apply, together with the dates.
                if (sheet === "warehouse") setWarehouseId(option.key ? Number(option.key) : undefined);
                else setUser(option.key || undefined);
                setSheet(null);
              }}
            >
              <Text style={styles.strong}>{option.label}</Text>
            </TouchableOpacity>
          ))}
        </ScrollView>
      </BottomSheet>
    </Screen>
  );
}

const styles = StyleSheet.create({
  content: { paddingBottom: spacing.xxxl, gap: spacing.md },
  flex: { flex: 1 },
  dates: { flexDirection: "row", gap: spacing.md },
  chips: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  chip: { paddingVertical: spacing.sm, paddingHorizontal: spacing.md, borderRadius: radius.md, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface },
  chipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  chipText: { ...typography.bodyStrong, color: colors.textPrimary },
  chipTextOn: { color: colors.textOnPrimary },
  select: { flex: 1, backgroundColor: colors.surface, borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md },
  card: { gap: spacing.xs },
  section: { ...typography.title, color: colors.textPrimary, marginTop: spacing.md },
  heading: { ...typography.subtitle, color: colors.textPrimary },
  strong: { ...typography.bodyStrong, color: colors.textPrimary },
  meta: { ...typography.caption, color: colors.textSecondary },
  late: { color: colors.dangerText },
  link: { ...typography.bodyStrong, color: colors.primary, paddingVertical: spacing.sm, textAlign: "center" },
  figures: { flexDirection: "row", flexWrap: "wrap" },
  figure: { width: "33.3%", paddingVertical: spacing.xs, paddingRight: spacing.xs },
  between: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", gap: spacing.md },
  line: { borderTopWidth: 1, borderTopColor: colors.border, paddingVertical: spacing.sm },
  material: { flexDirection: "row", gap: spacing.sm, paddingLeft: spacing.md, paddingTop: 2 },
  option: { paddingVertical: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border },
  error: { color: colors.dangerText },
});
