import { LinearGradient } from "expo-linear-gradient";
import { useCallback, useEffect, useRef, useState } from "react";
import { ActivityIndicator, Animated, RefreshControl, ScrollView, StyleSheet, Text, TouchableOpacity, useWindowDimensions, View } from "react-native";
import { getProductivityAnalysis, getProductivityMaterials, getProductivityOrders, type ProductivityFilter } from "../../api/endpoints";
import { useAuth } from "../../auth/AuthContext";
import { Ring, StorageBar } from "../../components/dashboard/DashboardParts";
import { AppIcon } from "../../components/ui/AppIcon";
import { BottomSheet } from "../../components/ui/BottomSheet";
import { Button } from "../../components/ui/Button";
import { Card } from "../../components/ui/Card";
import { DateField, formatDate } from "../../components/ui/DateField";
import { PieChart, topSlices } from "../../components/ui/PieChart";
import { Screen } from "../../components/ui/Screen";
import { SearchField } from "../../components/ui/SearchField";
import { SkeletonList } from "../../components/ui/Skeleton";
import { StatusBadge } from "../../components/ui/StatusBadge";
import { colors, gradients, radius, shadow, spacing, typography, themed } from "../../theme";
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
type Tab = "overview" | "people" | "orders" | "breakdown";
const TABS: { value: Tab; label: string }[] = [
  { value: "overview", label: "Overview" },
  { value: "people", label: "People" },
  { value: "orders", label: "Orders" },
  { value: "breakdown", label: "Breakdown" },
];

/** A light fill growing from the left edge of the card it sits in (first child, behind the content): 100% reaches the card's right edge. */
function FillBehind({ percent, color }: { percent: number; color: string }) {
  const [value] = useState(() => new Animated.Value(0));
  useEffect(() => {
    Animated.timing(value, { toValue: Math.max(0, Math.min(100, Number.isFinite(percent) ? percent : 0)), duration: 700, useNativeDriver: false }).start();
  }, [percent, value]);
  return (
    <View pointerEvents="none" style={StyleSheet.absoluteFill}>
      <Animated.View style={{ height: "100%", backgroundColor: color, width: value.interpolate({ inputRange: [0, 100], outputRange: ["0%", "100%"] }) }} />
    </View>
  );
}

/** The tab titles above a swipeable pager: the title of the page you are on is full strength and the others are greyed out; both the titles
 * and the underline follow your finger as you swipe, and tapping a title slides to that page. */
function PivotHeader({ tabs, scrollX, width, onSelect }: { tabs: { value: string; label: string }[]; scrollX: Animated.Value; width: number; onSelect: (index: number) => void }) {
  const cell = width / tabs.length;
  const last = tabs.length - 1;
  return (
    <View style={styles.pivot}>
      <View style={styles.pivotRow}>
        {tabs.map((t, i) => (
          <TouchableOpacity key={t.value} style={{ width: cell }} onPress={() => onSelect(i)} accessibilityRole="tab" hitSlop={{ top: 8, bottom: 8 }}>
            <Animated.Text
              numberOfLines={1}
              adjustsFontSizeToFit
              style={[styles.pivotText, {
                opacity: scrollX.interpolate({ inputRange: [(i - 1) * width, i * width, (i + 1) * width], outputRange: [0.38, 1, 0.38], extrapolate: "clamp" }),
              }]}
            >
              {t.label}
            </Animated.Text>
          </TouchableOpacity>
        ))}
      </View>
      <Animated.View
        style={[styles.pivotBar, {
          width: cell * 0.5,
          marginLeft: cell * 0.25,
          transform: [{ translateX: scrollX.interpolate({ inputRange: [0, Math.max(1, last * width)], outputRange: [0, last * cell], extrapolate: "clamp" }) }],
        }]}
      />
    </View>
  );
}

/** One filter in the row under the Inward/Outward toggle: tap to change it; a filled chip means a filter is on. */
function FilterChip({ icon, label, active, onPress, onClear }: {
  icon: React.ComponentProps<typeof AppIcon>["name"]; label: string; active?: boolean; onPress: () => void; onClear?: () => void;
}) {
  return (
    <TouchableOpacity style={[styles.chip, active && styles.chipOn]} onPress={onPress} accessibilityRole="button" accessibilityLabel={label}>
      <AppIcon name={icon} size={15} color={active ? colors.primary : colors.textSecondary} />
      <Text style={[styles.chipText, active && styles.chipTextOn]} numberOfLines={1}>{label}</Text>
      {onClear ? (
        <TouchableOpacity onPress={onClear} hitSlop={8} accessibilityRole="button" accessibilityLabel="Clear">
          <AppIcon name="close-circle" size={16} color={colors.primary} />
        </TouchableOpacity>
      ) : null}
    </TouchableOpacity>
  );
}

/** A full-width segmented control: one option is always selected. */
function Segmented<T extends string | boolean>({ options, value, onChange }: { options: { value: T; label: string }[]; value: T; onChange: (v: T) => void }) {
  return (
    <View style={styles.segmented}>
      {options.map((o) => {
        const on = o.value === value;
        return (
          <TouchableOpacity key={String(o.value)} style={[styles.segment, on && styles.segmentOn]} onPress={() => onChange(o.value)}
            accessibilityRole="button" accessibilityState={{ selected: on }}>
            <Text style={[styles.segmentText, on && styles.segmentTextOn]} numberOfLines={1} adjustsFontSizeToFit>{o.label}</Text>
          </TouchableOpacity>
        );
      })}
    </View>
  );
}

function Metric({ label, value, tone }: { label: string; value: string; tone?: "danger" | "success" | "warning" }) {
  const color = tone === "danger" ? colors.dangerText : tone === "success" ? colors.successText : tone === "warning" ? colors.warningText : colors.textPrimary;
  return (
    <View style={styles.metric}>
      <Text style={[styles.metricValue, { color }]} numberOfLines={1} adjustsFontSizeToFit maxFontSizeMultiplier={1.2}>{value}</Text>
      <Text style={styles.metricLabel} numberOfLines={2}>{label}</Text>
    </View>
  );
}

function Bar({ percent, color = colors.primary }: { percent: number; color?: string }) {
  const width = Math.max(0, Math.min(100, Number.isFinite(percent) ? percent : 0));
  return <View style={styles.track}><View style={[styles.fill, { width: `${width}%`, backgroundColor: color }]} /></View>;
}

const initialsOf = (name: string) => name.split(" ").filter(Boolean).slice(0, 2).map((p) => p[0]?.toUpperCase()).join("") || "?";

function SectionTitle({ title, caption }: { title: string; caption?: string }) {
  return (
    <View style={styles.sectionTitle}>
      <Text style={styles.section}>{title}</Text>
      {caption ? <Text style={styles.meta}>{caption}</Text> : null}
    </View>
  );
}

/** "Under 4 hours" -> "<4h", "1 - 3 days" -> "1-3d": short enough to sit under a column. */
const shortBucket = (name: string) =>
  name.replace(/under\s+/i, "<").replace(/over\s+/i, ">").replace(/\s*-\s*/, "–").replace(/\s*hours?/i, "h").replace(/\s*days?/i, "d");

/** Open orders by how long they have waited: one column per age band, greener when fresh and redder when old. Tap a column for its detail. */
function AgeChart({ buckets }: { buckets: { bucket: string; orders: number; boxes: number }[] }) {
  const lastWithOrders = buckets.reduce((found, b, i) => (b.orders > 0 ? i : found), -1);
  const [picked, setPicked] = useState<number | null>(null);
  const active = picked ?? (lastWithOrders >= 0 ? lastWithOrders : 0);
  const max = Math.max(1, ...buckets.map((b) => b.orders));
  const totalOpen = buckets.reduce((sum, b) => sum + b.orders, 0);
  const scale = [colors.success, "#84cc16", colors.warning, "#ea580c", colors.danger];
  const tone = (i: number) => scale[Math.min(scale.length - 1, Math.round((i / Math.max(1, buckets.length - 1)) * (scale.length - 1)))];
  const chosen = buckets[active];
  return (
    <Card style={styles.card}>
      <View style={styles.between}>
        <Text style={styles.heading}>Age of open orders</Text>
        <Text style={styles.strong}>{totalOpen} open</Text>
      </View>
      <View style={styles.ageChart}>
        {buckets.map((b, i) => {
          const on = i === active;
          return (
            <TouchableOpacity key={b.bucket} style={styles.ageCol} onPress={() => setPicked(i)} accessibilityRole="button" accessibilityState={{ selected: on }}
              accessibilityLabel={`${b.bucket}: ${b.orders} order(s), ${boxesText(b.boxes)} boxes`}>
              <Text style={[styles.ageCount, { color: b.orders > 0 ? colors.textPrimary : colors.textMuted }]}>{b.orders}</Text>
              <View style={styles.ageTrack}>
                <View style={[styles.ageBar, { height: b.orders > 0 ? Math.max(8, (b.orders / max) * 100) : 3, backgroundColor: b.orders > 0 ? tone(i) : colors.border, opacity: on ? 1 : 0.55 }]} />
              </View>
              <Text style={[styles.ageLabel, on && styles.ageLabelOn]} numberOfLines={1}>{shortBucket(b.bucket)}</Text>
            </TouchableOpacity>
          );
        })}
      </View>
      {chosen ? (
        <View style={[styles.ageDetail, { borderLeftColor: tone(active) }]}>
          <Text style={styles.strong}>{chosen.bucket}</Text>
          <Text style={styles.meta}>{chosen.orders} order(s) · {boxesText(chosen.boxes)} boxes</Text>
        </View>
      ) : null}
    </Card>
  );
}

/** "Warehouse Supervisor (supervisor1@godrejwms)" -> the name, and the part in brackets kept for a smaller line under it. */
function splitName(full: string): { title: string; sub?: string } {
  const match = full.match(/^(.*?)\s*\((.*)\)\s*$/);
  return match && match[1] ? { title: match[1], sub: match[2] } : { title: full };
}

/** One person in the ranked list. The light fill behind the top part of the card shows their share of the work - the top person's card is
 * filled edge to edge, one with half as much is filled halfway. Tap to open the rest of their figures and the button that filters the page. */
function PersonRow({ name, subtitle, value, unit, fillPercent, summary, targetPercent, details, selected, onSelect }: {
  name: string; subtitle?: string; value: string; unit: string; fillPercent: number; summary: string; targetPercent: number | null;
  details: [string, string][]; selected: boolean; onSelect: () => void;
}) {
  const [open, setOpen] = useState(false);
  const { title, sub } = splitName(name);
  const caption = [subtitle, sub].filter(Boolean).join(" · ");
  const tone = targetPercent === null ? "neutral" : targetPercent >= 80 ? "success" : targetPercent >= 50 ? "warning" : "danger";
  return (
    <View style={[styles.personRow, selected && styles.personRowOn]}>
      <TouchableOpacity onPress={() => setOpen(!open)} accessibilityRole="button" accessibilityState={{ expanded: open }}
        accessibilityLabel={`${name}, ${value} ${unit}, ${summary}${targetPercent !== null ? `, ${targetPercent} percent in target` : ""}`}>
        <FillBehind percent={fillPercent} color={selected ? colors.fillSoftOn : colors.fillSoft} />
        <View style={styles.personHead}>
          <View style={styles.personTop}>
            <View style={[styles.avatar, styles.avatarOnFill, selected && styles.avatarOn]}><Text style={[styles.avatarText, selected && styles.avatarTextOn]}>{initialsOf(title)}</Text></View>
            <View style={styles.flex}>
              <Text style={styles.strong} numberOfLines={1}>{title}</Text>
              {caption ? <Text style={styles.metaOnFill} numberOfLines={1}>{caption}</Text> : null}
            </View>
            <View style={styles.personValue}>
              <Text style={styles.personValueText}>{value}</Text>
              <Text style={styles.metaOnFill}>{unit}</Text>
            </View>
          </View>
          <View style={styles.personBottom}>
            <Text style={[styles.metaOnFill, styles.flex]} numberOfLines={1}>{summary}</Text>
            {targetPercent !== null ? <StatusBadge label={`${targetPercent}% in target`} tone={tone} variant="soft" /> : null}
            <AppIcon name={open ? "chevron-up" : "chevron-down"} size={16} color={colors.textSecondary} />
          </View>
        </View>
      </TouchableOpacity>
      {open ? (
        <View style={styles.personMore}>
          {details.length > 0 ? <View style={styles.metricGrid}>{details.map(([l, v]) => <Metric key={l} label={l} value={v} />)}</View> : null}
          <TouchableOpacity style={[styles.filterButton, selected && styles.filterButtonOn]} onPress={onSelect} accessibilityRole="button"
            accessibilityLabel={selected ? "Show all users" : `Show only ${name}`}>
            <AppIcon name={selected ? "close-circle-outline" : "funnel-outline"} size={16} color={selected ? colors.textOnPrimary : colors.primary} />
            <Text style={[styles.filterButtonText, selected && styles.filterButtonTextOn]} numberOfLines={1}>{selected ? "Show all users" : "Show only this person"}</Text>
          </TouchableOpacity>
        </View>
      ) : null}
    </View>
  );
}

/** An order: the headline up front (reference, late or on time, status, boxes, how far along), who did what under a tap. */
function OrderCard({ o, tat }: { o: ProductivityOrderDto; tat: string }) {
  const [open, setOpen] = useState(false);
  return (
    <TouchableOpacity style={styles.order} onPress={() => setOpen(!open)} activeOpacity={0.8} accessibilityRole="button" accessibilityState={{ expanded: open }}>
      <View style={styles.between}>
        <Text style={[styles.heading, styles.flex]} numberOfLines={1}>{o.referenceNumber}</Text>
        {o.withinTarget === false ? <StatusBadge label={`Late · ${tat}`} tone="danger" /> : <StatusBadge label={tat} tone={o.withinTarget ? "success" : "neutral"} variant="soft" />}
      </View>
      <View style={styles.targetRow}>
        <Text style={[styles.meta, styles.flex]} numberOfLines={1}>{o.status} · {boxesText(o.boxes)} boxes</Text>
        <Text style={styles.meta}>{o.submittedItems}/{o.items} done</Text>
        <AppIcon name={open ? "chevron-up" : "chevron-down"} size={16} color={colors.textMuted} />
      </View>
      <Bar percent={o.items > 0 ? (o.submittedItems / o.items) * 100 : 0} color={colors.info} />
      {open ? (
        <View style={styles.orderMore}>
          <Text style={styles.meta}>Uploaded {o.uploadedLocal} by {o.uploadedBy}</Text>
          {o.pickers.length ? <Text style={styles.meta}>Submitted by {o.pickers.join(", ")}</Text> : null}
          {o.completedBy ? <Text style={styles.meta}>Completed by {o.completedBy} · {o.completedLocal}</Text> : null}
        </View>
      ) : null}
    </TouchableOpacity>
  );
}

/** The long caveat about how times are worked out, kept to one line until asked for. */
function AboutNote() {
  const [open, setOpen] = useState(false);
  return (
    <TouchableOpacity style={styles.note} onPress={() => setOpen(!open)} activeOpacity={0.8} accessibilityRole="button" accessibilityState={{ expanded: open }}>
      <View style={styles.noteHead}>
        <AppIcon name="information-circle-outline" size={16} color={colors.textMuted} />
        <Text style={[styles.strong, styles.flex]}>About these numbers</Text>
        <AppIcon name={open ? "chevron-up" : "chevron-down"} size={16} color={colors.textMuted} />
      </View>
      {open ? (
        <Text style={styles.meta}>
          Times come from actions in the app, not from physical work. Only the latest submission of a location or pick is kept. Holidays are not
          considered. Shift, targets and the Excel export are on the web app.
        </Text>
      ) : null}
    </TouchableOpacity>
  );
}

const MATERIALS_SHOWN = 15;
/** The master data has runs of spaces in descriptions; show them as one. */
const tidy = (text: string) => text.replace(/\s+/g, " ").trim();
type BreakdownSlice = ProductivityBreakdownDto["slices"][number];

/** Everything behind one destination / AOP Code: its totals up top, then its materials ranked by boxes, searchable, each with a bar showing
 * its size against the biggest one. Opens in a sheet so the long list gets the whole screen instead of stretching the page. */
function MaterialsSheet({ slice, onClose }: { slice: BreakdownSlice | null; onClose: () => void }) {
  const [query, setQuery] = useState("");
  const [shown, setShown] = useState(MATERIALS_SHOWN);
  const materials = slice?.topMaterials ?? [];
  const needle = query.trim().toLowerCase();
  const matches = needle ? materials.filter((m) => `${m.materialNumber} ${m.description}`.toLowerCase().includes(needle)) : materials;
  const biggest = Math.max(1, ...materials.map((m) => m.boxes));
  const completedPercent = slice && slice.boxes > 0 ? ((slice.boxes - slice.pendingBoxes) / slice.boxes) * 100 : 0;
  const close = () => { setQuery(""); setShown(MATERIALS_SHOWN); onClose(); };
  return (
    <BottomSheet visible={slice !== null} title={slice?.name ?? ""} onClose={close} maxHeightPercent={88}>
      {slice ? (
        <ScrollView showsVerticalScrollIndicator={false} keyboardShouldPersistTaps="handled" contentContainerStyle={styles.sheetBody}>
          <View style={styles.metricRow}>
            <Metric label="Boxes" value={boxesText(slice.boxes)} />
            <Metric label="Share" value={`${slice.percent}%`} />
            <Metric label="Orders" value={String(slice.orders)} />
          </View>
          <View style={styles.between}>
            <Text style={styles.meta}>Completed</Text>
            <Text style={styles.strong}>{slice.pendingBoxes > 0 ? `${boxesText(slice.pendingBoxes)} not completed` : "All completed"}</Text>
          </View>
          <Bar percent={completedPercent} color={colors.success} />

          <View style={styles.divider} />
          <View style={styles.between}>
            <Text style={styles.heading}>Materials</Text>
            <Text style={styles.meta}>{materials.length} item(s)</Text>
          </View>
          {materials.length > MATERIALS_SHOWN ? <SearchField value={query} onChangeText={(t) => { setQuery(t); setShown(MATERIALS_SHOWN); }} placeholder="Search material number or description" autoCorrect={false} /> : null}
          {matches.length === 0 ? <Text style={styles.meta}>{materials.length === 0 ? "No materials recorded." : "No material matches."}</Text> : null}
          {matches.slice(0, shown).map((m, i) => (
            <View key={m.materialNumber} style={styles.materialRow}>
              <Text style={styles.materialRank}>{i + 1}</Text>
              <View style={styles.flex}>
                <Text style={styles.materialName} numberOfLines={2}>{tidy(m.description) || "No description"}</Text>
                <Text style={styles.meta}>{m.materialNumber}</Text>
                <Bar percent={(m.boxes / biggest) * 100} />
              </View>
              <View style={styles.materialBoxes}>
                <Text style={styles.strong}>{boxesText(m.boxes)}</Text>
                <Text style={styles.meta}>{slice.boxes > 0 ? `${Math.round((m.boxes * 1000) / slice.boxes) / 10}%` : ""}</Text>
              </View>
            </View>
          ))}
          {matches.length > shown ? (
            <TouchableOpacity onPress={() => setShown(shown + MATERIALS_SHOWN)} accessibilityRole="button">
              <Text style={styles.link}>Show more ({shown} of {matches.length})</Text>
            </TouchableOpacity>
          ) : null}
        </ScrollView>
      ) : null}
    </BottomSheet>
  );
}

/** One destination / AOP Code ring chart with the list underneath; tapping a row opens its materials. */
function Breakdown({ title, data, note }: { title: string; data: ProductivityBreakdownDto; note?: string }) {
  const [all, setAll] = useState(false);
  const [picked, setPicked] = useState<BreakdownSlice | null>(null);
  return (
    <Card style={styles.card}>
      <View style={styles.between}>
        <Text style={styles.heading}>{title}</Text>
        <Text style={styles.strong}>{boxesText(data.totalBoxes)} boxes</Text>
      </View>
      <PieChart slices={topSlices(data.slices.map((s) => ({ name: s.name, value: s.boxes })))} />
      {(all ? data.slices : data.slices.slice(0, SHOWN_ROWS)).map((s) => (
        <TouchableOpacity key={s.name} style={styles.line} onPress={() => setPicked(s)} accessibilityRole="button"
          accessibilityLabel={`${s.name}, ${boxesText(s.boxes)} boxes. Show materials`}>
          <View style={styles.between}>
            <Text style={[styles.strong, styles.flex]} numberOfLines={1}>{s.name}</Text>
            <Text style={styles.strong}>{boxesText(s.boxes)}</Text>
            <AppIcon name="chevron-forward" size={14} color={colors.textMuted} />
          </View>
          <Bar percent={s.percent} />
          <Text style={styles.meta}>{s.percent}% · {s.orders} order(s){s.pendingBoxes > 0 ? ` · ${boxesText(s.pendingBoxes)} not completed` : ""}</Text>
        </TouchableOpacity>
      ))}
      {data.slices.length > SHOWN_ROWS ? (
        <TouchableOpacity onPress={() => setAll(!all)}><Text style={styles.link}>{all ? "Show fewer" : `Show all ${data.slices.length}`}</Text></TouchableOpacity>
      ) : null}
      {note ? <Text style={styles.meta}>{note}</Text> : null}
      <MaterialsSheet slice={picked} onClose={() => setPicked(null)} />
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
  const { width } = useWindowDimensions();
  const [scrollX] = useState(() => new Animated.Value(0));
  const pager = useRef<ScrollView>(null);
  const [pagerHeight, setPagerHeight] = useState(0);
  const [filtersOpen, setFiltersOpen] = useState(false);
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
    setFiltersOpen(false);
  };

  const lastThirtyDays = () => {
    setFrom(undefined);
    setTo(undefined);
    setApplied({ warehouseId });
    setReload((n) => n + 1);
    setFiltersOpen(false);
  };

  const button = direction === "Inward" ? "Unloading Completed" : "Loading Completed";
  const minutes = (d: DurationDto | null) => (d ? (working ? d.workingMinutes : d.elapsedMinutes) : null);
  const time = (d: DurationDto | null) => duration(minutes(d));
  const percent = (value: number | null) => (value === null ? "-" : `${value}%`);
  const userName = data?.users.find((u) => u.userName === user)?.fullName ?? "All users";
  const warehouseName = data?.warehouses.find((w) => w.id === warehouseId)?.code ?? "All warehouses";
  const period = data ? `${formatDate(data.from)} – ${formatDate(data.to)}` : "Last 30 days";
  // Short form for the chip: the year is left out when both dates share it (the Overview note and the date panel show it in full).
  const periodChip = data ? (data.from.slice(0, 4) === data.to.slice(0, 4) ? `${formatDate(data.from).slice(0, 6)} – ${formatDate(data.to).slice(0, 6)}` : period) : period;
  const withinTarget = data?.kpis.withinTargetPercent ?? null;
  const targetColor = withinTarget === null ? "#94a3b8" : withinTarget >= 80 ? "#34d399" : withinTarget >= 50 ? "#fbbf24" : "#f87171";
  const toggleUser = (userKey: string) => setUser(user === userKey ? undefined : userKey);

  const pages: { key: Tab; content: React.ReactNode }[] = data ? [
    { key: "overview", content: (<>
                  <View style={styles.heroShadow}>
                    <LinearGradient colors={[...gradients.hero]} start={{ x: 0, y: 0 }} end={{ x: 1, y: 1 }} style={styles.hero}>
                      <View style={styles.heroLeft}>
                        <Text style={styles.heroKicker}>AVERAGE TAT</Text>
                        <Text style={styles.heroValue} numberOfLines={1} adjustsFontSizeToFit>{time(data.kpis.average)}</Text>
                        <Text style={styles.heroSub}>Median {time(data.kpis.median)}</Text>
                        <Text style={styles.heroSub}>9 of 10 within {time(data.kpis.percentile90)}</Text>
                        <Text style={styles.heroTarget}>Target {duration(data.targetMinutes)} working time</Text>
                      </View>
                      <View style={styles.heroRing}>
                        <Ring percent={withinTarget ?? 0} size={104} stroke={10} color={targetColor} />
                        <View style={styles.heroRingLabel} pointerEvents="none">
                          <Text style={styles.heroRingValue}>{percent(withinTarget)}</Text>
                          <Text style={styles.heroRingCaption}>within target</Text>
                        </View>
                      </View>
                    </LinearGradient>
                  </View>
                  <View style={styles.info}>
                    <AppIcon name="information-circle-outline" size={16} color={colors.infoText} />
                    <Text style={styles.infoText}>Orders uploaded {formatDate(data.from)} to {formatDate(data.to)} · upload to {button}</Text>
                  </View>

                  <StorageBar
                    title="Orders"
                    total={data.kpis.uploaded}
                    totalText={`${data.kpis.uploaded.toLocaleString("en-IN")} uploaded`}
                    segments={[
                      { key: "done", label: button, value: data.kpis.completed, color: colors.successSolid },
                      { key: "open", label: "Open", value: data.kpis.open, color: colors.warning },
                      { key: "rejected", label: "Rejected", value: data.kpis.rejected, color: colors.dangerSolid },
                      ...(data.kpis.notRequired > 0
                        ? [{ key: "none", label: "Nothing to complete", value: data.kpis.notRequired, color: colors.neutralBar, textColor: colors.neutralBarText }]
                        : []),
                    ]}
                    footer={[
                      { label: "Boxes completed", value: boxesText(data.kpis.completedBoxes) },
                      { label: "Total boxes", value: boxesText(data.kpis.boxes) },
                    ]}
                  />

                  <Card style={styles.card}>
                    <Text style={styles.heading}>Where the time goes</Text>
                    <PieChart format={duration} slices={data.stages.map((s) => ({ name: s.name, value: working ? s.totalWorkingMinutes : s.totalElapsedMinutes }))} />
                    {data.stages.map((s) => (
                      <View key={s.name} style={styles.between}><Text style={styles.meta}>{s.name} (average)</Text><Text style={styles.strong}>{time(s.average)}</Text></View>
                    ))}
                  </Card>

                  <AgeChart buckets={data.aging} />

                  <Card style={styles.card}>
                    <Text style={styles.heading}>Boxes by picker</Text>
                    <PieChart slices={topSlices(data.pickers.map((p) => ({ name: p.fullName, value: p.boxes })))} />
                  </Card>
                </>) },
    { key: "people", content: (<>
                  <SectionTitle title="Picker productivity" caption="Who submitted the picks" />
                  {data.pickers.length === 0 ? <Text style={styles.meta}>No submissions in this period.</Text> : null}
                  {data.pickers.length > 0 ? (
                    <View style={styles.personList}>
                      {data.pickers.map((p, i) => (
                        <PersonRow key={p.userName} name={p.fullName} value={boxesText(p.boxes)} unit="boxes"
                          fillPercent={(p.boxes / Math.max(1, ...data.pickers.map((x) => x.boxes))) * 100}
                          summary={`${p.orders} orders · ${time(p.averageResponse)} avg to submit`} targetPercent={p.withinTargetPercent}
                          selected={user === p.userName} onSelect={() => toggleUser(p.userName)}
                          details={[
                            ["Share of boxes", `${p.sharePercent}%`], ["Lines / picks", String(p.items)], ["Active days", String(p.activeDays)],
                            ["Boxes / day", boxesText(p.boxesPerActiveDay)], ["Gap (estimate)", duration(p.typicalGapMinutes)], ["Short / skipped", `${p.shortPicks} / ${p.skippedPicks}`],
                          ]} />
                      ))}
                    </View>
                  ) : null}

                  <SectionTitle title="Completed by" caption="Who closed the orders" />
                  {data.completers.length === 0 ? <Text style={styles.meta}>Nothing completed or rejected in this period.</Text> : null}
                  {data.completers.length > 0 ? (
                    <View style={styles.personList}>
                      {data.completers.map((c, i) => (
                        <PersonRow key={c.userName} name={c.fullName} subtitle={c.role} value={String(c.orders)} unit="orders"
                          fillPercent={(c.orders / Math.max(1, ...data.completers.map((x) => x.orders))) * 100}
                          summary={`${boxesText(c.boxes)} boxes · ${time(c.averageTat)} avg TAT`} targetPercent={c.withinTargetPercent}
                          selected={user === c.userName} onSelect={() => toggleUser(c.userName)}
                          details={[["Wait to close", time(c.averageWait)], ["Rejections", String(c.rejections)]]} />
                      ))}
                    </View>
                  ) : null}

                  <SectionTitle title="Uploaded by" />
                  <Card style={styles.card}>
                    {data.uploaders.map((u, i) => (
                      <View key={u.userName} style={[styles.uploader, i > 0 && styles.uploaderDivider]}>
                        <View style={styles.avatar}><Text style={styles.avatarText}>{initialsOf(u.fullName)}</Text></View>
                        <View style={styles.flex}>
                          <Text style={styles.strong} numberOfLines={1}>{u.fullName}</Text>
                          <Text style={styles.meta}>{u.uploaded} uploaded · {u.rejected} rejected ({u.rejectedPercent}%)</Text>
                        </View>
                      </View>
                    ))}
                  </Card>
                </>) },
    { key: "orders", content: (<>
                  <Segmented<ProductivityOrderFilter> options={ORDER_FILTERS.map((f) => ({ value: f, label: f }))} value={orderFilter} onChange={(f) => void showOrders(f, 1)} />
                  {orders === null ? <ActivityIndicator color={colors.primary} /> : null}
                  {orders?.length === 0 ? <Text style={styles.meta}>{orderFilter === "Late" ? "No order is over target in this period." : "No orders in this period."}</Text> : null}
                  {orders?.map((o) => <OrderCard key={o.id} o={o} tat={time(o.tat)} />)}
                  {orders && orders.length < orderTotal ? (
                    <TouchableOpacity onPress={() => void showOrders(orderFilter, orderPage + 1)} accessibilityRole="button">
                      <Text style={styles.link}>Load more ({orders.length} of {orderTotal})</Text>
                    </TouchableOpacity>
                  ) : null}
                </>) },
    { key: "breakdown", content: (<>
                  <Text style={styles.meta}>Selected period and warehouse; rejected orders left out. The user filter does not apply here.</Text>
                  {materials === null ? <ActivityIndicator color={colors.primary} /> : (
                    <>
                      <Breakdown title="Destination-wise pullout" data={materials.destinations} />
                      <Breakdown title="AOP Code-wise inward" data={materials.aopInward}
                        note={materials.unsavedInwardBoxes > 0 ? `${boxesText(materials.unsavedInwardBoxes)} uploaded box(es) have no saved material and are not in this chart.` : undefined} />
                      <Breakdown title="AOP Code-wise outward" data={materials.aopOutward} />
                    </>
                  )}
                </>) },
  ] : [];

  return (
    <Screen>
      <View style={styles.sticky}>
        <Segmented<ProductivityDirection>
          options={[{ value: "Inward", label: "Inward" }, { value: "Outward", label: "Outward" }]}
          value={direction}
          onChange={(v) => {
            if (v === direction) return;
            setUser(undefined);
            setData(null);
            // The page set starts again on Overview, so the tab titles and underline must start there too.
            scrollX.setValue(0);
            setDirection(v);
          }}
        />
        <View style={styles.chipRow}>
          <FilterChip icon="calendar-outline" label={periodChip} active={filtersOpen} onPress={() => setFiltersOpen(!filtersOpen)} />
          <FilterChip icon="person-outline" label={userName} active={user !== undefined} onPress={() => setSheet("user")}
            onClear={user ? () => setUser(undefined) : undefined} />
          {data && data.warehouses.length > 1 ? (
            <FilterChip icon="business-outline" label={warehouseName} active={warehouseId !== undefined} onPress={() => setSheet("warehouse")} />
          ) : null}
          <FilterChip icon={working ? "time-outline" : "infinite-outline"} label={working ? "Working" : "24x7"} onPress={() => setWorking(!working)} />
        </View>
        {filtersOpen ? (
          <View style={styles.filterPanel}>
            <View style={styles.dates}>
              <DateField label="From date" value={from} onChange={setFrom} />
              <DateField label="To date" value={to} onChange={setTo} />
            </View>
            <View style={styles.dates}>
              <View style={styles.flex}><Button title="Apply" onPress={apply} disabled={loading} /></View>
              <View style={styles.flex}><Button title="Last 30 days" variant="secondary" onPress={lastThirtyDays} disabled={loading} /></View>
            </View>
          </View>
        ) : null}
      </View>

      {error ? <Text style={[styles.error, styles.errorBar]}>{error}</Text> : null}

      {!data ? (
        error ? null : <View style={styles.body}><SkeletonList /></View>
      ) : (
        <>
          <PivotHeader tabs={TABS} scrollX={scrollX} width={width} onSelect={(i) => pager.current?.scrollTo({ x: i * width, animated: true })} />
          {loading ? <ActivityIndicator color={colors.primary} style={styles.pagerLoading} /> : null}
          <Animated.ScrollView
            ref={pager as never}
            horizontal
            pagingEnabled
            bounces={false}
            showsHorizontalScrollIndicator={false}
            scrollEventThrottle={16}
            onLayout={(e) => setPagerHeight(e.nativeEvent.layout.height)}
            onScroll={Animated.event([{ nativeEvent: { contentOffset: { x: scrollX } } }], { useNativeDriver: true })}
            style={styles.pager}
          >
            {pages.map((page) => (
              <View key={page.key} style={{ width, height: pagerHeight || undefined }}>
                <ScrollView
                  contentContainerStyle={styles.pageContent}
                  showsVerticalScrollIndicator={false}
                  keyboardShouldPersistTaps="handled"
                  nestedScrollEnabled
                  refreshControl={<RefreshControl refreshing={false} onRefresh={() => void load()} tintColor={colors.primary} />}
                >
                  {page.content}
                  <AboutNote />
                </ScrollView>
              </View>
            ))}
          </Animated.ScrollView>
        </>
      )}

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
                // The user and the warehouse apply at once; the dates with Apply.
                if (sheet === "warehouse") {
                  const id = option.key ? Number(option.key) : undefined;
                  setWarehouseId(id);
                  setApplied({ from, to, warehouseId: id });
                  setReload((n) => n + 1);
                } else setUser(option.key || undefined);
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

const styles = themed(() => ({
  content: { paddingBottom: spacing.xxxl },
  pager: { flex: 1 },
  pageContent: { padding: spacing.lg, paddingBottom: spacing.xxxl, gap: spacing.md },
  pagerLoading: { position: "absolute", top: 8, right: 16, zIndex: 2 },
  errorBar: { marginHorizontal: spacing.lg, marginTop: spacing.sm },
  pivot: { backgroundColor: colors.background, paddingTop: spacing.sm },
  pivotRow: { flexDirection: "row" },
  pivotText: { fontSize: 15, fontWeight: "800", color: colors.textPrimary, textAlign: "center", paddingVertical: spacing.sm },
  pivotBar: { height: 3, borderRadius: 2, backgroundColor: colors.primary },
  personList: { gap: spacing.md },
  personRow: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, overflow: "hidden", ...shadow.card },
  personRowOn: { borderColor: colors.primary, borderWidth: 2 },
  avatarOnFill: { backgroundColor: colors.surface },
  metaOnFill: { ...typography.caption, color: colors.textSecondary },
  sticky: { backgroundColor: colors.background, paddingHorizontal: spacing.lg, paddingTop: spacing.md, paddingBottom: spacing.sm, gap: spacing.sm },
  body: { padding: spacing.lg, gap: spacing.md },
  flex: { flex: 1, minWidth: 0 },
  gap: { gap: spacing.xs },
  dates: { flexDirection: "row", gap: spacing.md },
  segmented: { flexDirection: "row", backgroundColor: colors.surfaceAlt, borderRadius: radius.md, padding: 3 },
  segment: { flex: 1, paddingVertical: spacing.sm, paddingHorizontal: spacing.xs, borderRadius: radius.md - 3, alignItems: "center", justifyContent: "center" },
  segmentOn: { backgroundColor: colors.primary },
  segmentText: { ...typography.label, color: colors.textSecondary },
  segmentTextOn: { color: colors.textOnPrimary },
  chipRow: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  chip: { flexDirection: "row", alignItems: "center", gap: 5, maxWidth: 260, paddingVertical: spacing.sm, paddingHorizontal: 10, borderRadius: radius.pill, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface },
  chipOn: { backgroundColor: colors.primarySoft, borderColor: colors.primary },
  chipText: { ...typography.label, color: colors.textPrimary, flexShrink: 1 },
  chipTextOn: { color: colors.primaryText },
  filterBar: { flexDirection: "row", alignItems: "center", gap: spacing.md, backgroundColor: colors.surface, borderRadius: radius.md, borderWidth: 1, borderColor: colors.border, padding: spacing.md },
  filterPanel: { gap: spacing.md, backgroundColor: colors.surface, borderRadius: radius.md, borderWidth: 1, borderColor: colors.border, padding: spacing.md },
  select: { flex: 1, flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.xs, backgroundColor: colors.surface, borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md },
  card: { gap: spacing.sm },
  sectionTitle: { marginTop: spacing.sm },
  section: { ...typography.title, fontSize: 18, color: colors.textPrimary },
  heading: { ...typography.subtitle, color: colors.textPrimary },
  strong: { ...typography.bodyStrong, color: colors.textPrimary },
  meta: { ...typography.caption, color: colors.textSecondary },
  link: { ...typography.bodyStrong, color: colors.primaryLink, paddingVertical: spacing.sm, textAlign: "center" },
  between: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", gap: spacing.md },
  divider: { height: 1, backgroundColor: colors.border, marginVertical: spacing.xs },
  track: { height: 8, borderRadius: radius.pill, backgroundColor: colors.surfaceAlt, overflow: "hidden", marginVertical: 4 },
  fill: { height: 8, borderRadius: radius.pill },
  metricRow: { flexDirection: "row", marginTop: spacing.sm },
  metricGrid: { flexDirection: "row", flexWrap: "wrap", rowGap: spacing.md, marginTop: spacing.xs },
  metric: { width: "33.3%", paddingRight: spacing.xs },
  metricValue: { fontSize: 20, fontWeight: "800" },
  metricLabel: { ...typography.caption, color: colors.textSecondary, marginTop: 1 },
  heroShadow: { borderRadius: radius.xl, ...shadow.raised },
  hero: { borderRadius: radius.xl, padding: spacing.lg, flexDirection: "row", alignItems: "center", gap: spacing.md },
  heroLeft: { flex: 1, minWidth: 0 },
  heroKicker: { ...typography.label, color: colors.textOnDarkMuted, letterSpacing: 0.8 },
  heroValue: { fontSize: 36, fontWeight: "800", color: colors.textOnDarkPrimary, marginTop: 2 },
  heroSub: { ...typography.caption, color: colors.textOnDarkSecondary, marginTop: 2 },
  heroTarget: { ...typography.caption, color: colors.textOnDarkMuted, marginTop: spacing.sm },
  heroRing: { width: 104, height: 104, alignItems: "center", justifyContent: "center" },
  heroRingLabel: { position: "absolute", alignItems: "center" },
  heroRingValue: { fontSize: 20, fontWeight: "800", color: colors.textOnDarkPrimary },
  heroRingCaption: { fontSize: 10, color: colors.textOnDarkMuted },
  personHead: { padding: spacing.lg },
  personTop: { flexDirection: "row", alignItems: "center", gap: spacing.md, marginBottom: spacing.sm },
  personValue: { alignItems: "flex-end" },
  personValueText: { fontSize: 18, fontWeight: "800", color: colors.textPrimary },
  personBottom: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  personMore: { padding: spacing.lg, gap: spacing.lg, borderTopWidth: 1, borderTopColor: colors.border },
  filterButton: { flexDirection: "row", alignItems: "center", justifyContent: "center", gap: spacing.xs, borderRadius: radius.md, borderWidth: 1, borderColor: colors.primary, paddingVertical: spacing.sm },
  filterButtonOn: { backgroundColor: colors.primary },
  filterButtonText: { ...typography.label, color: colors.primaryLink },
  filterButtonTextOn: { color: colors.textOnPrimary },
  person: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.md, ...shadow.card },
  personOn: { borderColor: colors.primary, borderWidth: 2 },
  avatar: { width: 38, height: 38, borderRadius: 19, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center" },
  avatarOn: { backgroundColor: colors.primary },
  avatarText: { ...typography.label, color: colors.primaryText },
  avatarTextOn: { color: colors.textOnPrimary },
  sharePill: { backgroundColor: colors.primarySoft, borderRadius: radius.pill, paddingHorizontal: spacing.sm, paddingVertical: 3 },
  sharePillText: { ...typography.label, color: colors.primaryText },
  targetRow: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginTop: spacing.xs },
  uploader: { flexDirection: "row", alignItems: "center", gap: spacing.md, paddingVertical: spacing.sm },
  uploaderDivider: { borderTopWidth: 1, borderTopColor: colors.border },
  orderMore: { gap: 3, marginTop: spacing.sm, paddingTop: spacing.sm, borderTopWidth: 1, borderTopColor: colors.border },
  noteHead: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
  order: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.md, gap: 3, ...shadow.card },
  sheetBody: { gap: spacing.sm, paddingBottom: spacing.lg },
  materialRow: { flexDirection: "row", alignItems: "flex-start", gap: spacing.md, paddingVertical: spacing.sm, borderTopWidth: 1, borderTopColor: colors.border },
  materialRank: { ...typography.label, color: colors.textMuted, width: 22, paddingTop: 2 },
  materialName: { ...typography.bodyStrong, color: colors.textPrimary },
  materialBoxes: { alignItems: "flex-end", minWidth: 56 },
  line: { borderTopWidth: 1, borderTopColor: colors.border, paddingVertical: spacing.sm },
  rowName: { flexDirection: "row", alignItems: "center", gap: spacing.xs },
  info: { flexDirection: "row", gap: spacing.sm, alignItems: "flex-start", backgroundColor: colors.infoSoft, borderRadius: radius.md, padding: spacing.md },
  infoText: { ...typography.caption, color: colors.infoText, flex: 1 },
  ageChart: { flexDirection: "row", gap: spacing.xs, marginTop: spacing.sm },
  ageCol: { flex: 1, alignItems: "center" },
  ageCount: { fontSize: 15, fontWeight: "800", marginBottom: 4 },
  ageTrack: { height: 100, width: "100%", justifyContent: "flex-end", alignItems: "center" },
  ageBar: { width: "72%", borderTopLeftRadius: 8, borderTopRightRadius: 8 },
  ageLabel: { ...typography.caption, color: colors.textMuted, marginTop: 6 },
  ageLabelOn: { color: colors.textPrimary, fontWeight: "800" },
  ageDetail: { borderLeftWidth: 4, paddingLeft: spacing.md, marginTop: spacing.sm, gap: 2 },
  note: { gap: spacing.sm, backgroundColor: colors.surfaceAlt, borderRadius: radius.md, padding: spacing.md },
  option: { paddingVertical: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border },
  error: { ...typography.body, color: colors.dangerText, backgroundColor: colors.dangerSoft, padding: spacing.md, borderRadius: radius.md },
}));
