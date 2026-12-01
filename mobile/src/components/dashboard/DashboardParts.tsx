import type { Ionicons } from "@expo/vector-icons";
import { LinearGradient } from "expo-linear-gradient";
import { Text, TouchableOpacity, View } from "react-native";
import Svg, { Circle } from "react-native-svg";
import { colors, gradients, radius, shadow, spacing, typography, themed, lazyTheme } from "../../theme";
import { AppIcon } from "../ui/AppIcon";

type IconName = keyof typeof Ionicons.glyphMap;

export function SectionHeader({ title, caption, action }: { title: string; caption?: string; action?: { label: string; onPress: () => void } }) {
  return (
    <View style={styles.sectionHeader}>
      <View style={styles.sectionCopy}>
        <Text style={styles.sectionTitle}>{title}</Text>
        {caption ? <Text style={styles.sectionCaption}>{caption}</Text> : null}
      </View>
      {action ? (
        <TouchableOpacity onPress={action.onPress} hitSlop={8} accessibilityRole="button" accessibilityLabel={action.label}>
          <Text style={styles.sectionAction}>{action.label}</Text>
        </TouchableOpacity>
      ) : null}
    </View>
  );
}

/** A circular progress ring drawn with SVG; `percent` is clamped to 0-100. */
export function Ring({ percent, size, stroke, color }: { percent: number; size: number; stroke: number; color: string }) {
  const clamped = Math.max(0, Math.min(100, Number.isFinite(percent) ? percent : 0));
  const r = (size - stroke) / 2;
  const circumference = 2 * Math.PI * r;
  return (
    <Svg width={size} height={size}>
      <Circle cx={size / 2} cy={size / 2} r={r} stroke="rgba(255,255,255,0.14)" strokeWidth={stroke} fill="none" />
      <Circle
        cx={size / 2}
        cy={size / 2}
        r={r}
        stroke={color}
        strokeWidth={stroke}
        fill="none"
        strokeLinecap="round"
        strokeDasharray={`${(circumference * clamped) / 100} ${circumference}`}
        transform={`rotate(-90 ${size / 2} ${size / 2})`}
      />
    </Svg>
  );
}

interface HeroProps {
  occupancyPercent: number;
  occupied: string;
  total: string;
  stockBoxes: string;
  capacityBoxes: string;
  onPress?: () => void;
}

/** The headline card: pallet occupancy as a ring, with total stock and capacity beside it (web: Pallet occupancy + Total stock). */
export function OccupancyHero({ occupancyPercent, occupied, total, stockBoxes, capacityBoxes, onPress }: HeroProps) {
  const ringColor = occupancyPercent >= 90 ? "#f87171" : occupancyPercent >= 75 ? "#fbbf24" : "#34d399";
  const Wrapper = onPress ? TouchableOpacity : View;
  return (
    <Wrapper
      style={styles.heroShadow}
      {...(onPress ? { onPress, activeOpacity: 0.85, accessibilityRole: "button" as const } : {})}
      accessibilityLabel={`Pallet occupancy ${occupancyPercent.toFixed(1)} percent, ${occupied} of ${total} positions`}
    >
      <LinearGradient colors={[...gradients.hero]} start={{ x: 0, y: 0 }} end={{ x: 1, y: 1 }} style={styles.hero}>
        <View style={styles.heroRing}>
          <Ring percent={occupancyPercent} size={112} stroke={11} color={ringColor} />
          <View style={styles.heroRingLabel} pointerEvents="none">
            <Text style={styles.heroPercent} maxFontSizeMultiplier={1.2}>{occupancyPercent.toFixed(1)}%</Text>
            <Text style={styles.heroPercentCaption}>occupied</Text>
          </View>
        </View>
        <View style={styles.heroStats}>
          <Text style={styles.heroKicker}>PALLET OCCUPANCY</Text>
          <Text style={styles.heroPositions} numberOfLines={1} adjustsFontSizeToFit>
            {occupied} <Text style={styles.heroPositionsOf}>/ {total} positions</Text>
          </Text>
          <View style={styles.heroDivider} />
          <View style={styles.heroRow}>
            <View style={styles.heroCol}>
              <Text style={styles.heroStatValue} numberOfLines={1} adjustsFontSizeToFit>{stockBoxes}</Text>
              <Text style={styles.heroStatLabel}>Total stock</Text>
            </View>
            <View style={styles.heroCol}>
              <Text style={styles.heroStatValue} numberOfLines={1} adjustsFontSizeToFit>{capacityBoxes}</Text>
              <Text style={styles.heroStatLabel}>Capacity</Text>
            </View>
          </View>
        </View>
      </LinearGradient>
    </Wrapper>
  );
}

export interface QuickAction {
  key: string;
  label: string;
  icon: IconName;
  primary?: boolean;
  onPress: () => void;
}

/** Pill shortcuts under the hero (web header buttons: Inventory, Consolidated Pick-list, Inward). */
export function QuickActions({ actions }: { actions: QuickAction[] }) {
  if (actions.length === 0) return null;
  return (
    <View style={styles.actionRow}>
      {actions.map((a) => (
        <TouchableOpacity
          key={a.key}
          style={[styles.action, a.primary ? styles.actionPrimary : styles.actionPlain]}
          activeOpacity={0.8}
          onPress={a.onPress}
          accessibilityRole="button"
          accessibilityLabel={a.label}
        >
          <AppIcon name={a.icon} size={18} color={a.primary ? colors.onSolid : colors.primary} />
          <Text style={[styles.actionText, a.primary && styles.actionTextPrimary]} numberOfLines={2}>{a.label}</Text>
        </TouchableOpacity>
      ))}
    </View>
  );
}


export interface StorageSegment {
  key: string;
  label: string;
  value: number;
  color: string;
  /** Number colour inside the bar; defaults to white, so light segments need a dark one. */
  textColor?: string;
}

interface StorageProps {
  /** Card heading; "Locations" by default. */
  title?: string;
  segments: StorageSegment[];
  total: number;
  /** Text top right; "<total> total" by default. */
  totalText?: string;
  footer?: { label: string; value: string }[];
  onPress?: () => void;
}

/** One rounded bar split into coloured segments (like the iPhone storage bar), with a legend underneath. */
export function StorageBar({ title = "Locations", segments, total, totalText, footer, onPress }: StorageProps) {
  const Wrapper = onPress ? TouchableOpacity : View;
  const used = segments.reduce((sum, seg) => sum + Math.max(0, seg.value), 0);
  const rest = Math.max(0, total - used);
  const parts = [...segments, ...(rest > 0 ? [{ key: "other", label: "Other", value: rest, color: colors.neutralBar, textColor: colors.neutralBarText }] : [])];
  const denominator = Math.max(1, used + rest);
  return (
    <Wrapper
      style={styles.storage}
      {...(onPress ? { onPress, activeOpacity: 0.85, accessibilityRole: "button" as const } : {})}
      accessibilityLabel={`${title}: ${parts.map((p) => `${p.label} ${p.value}`).join(", ")}`}
    >
      <View style={styles.storageHead}>
        <Text style={styles.storageTitle}>{title}</Text>
        <Text style={styles.storageTotal}>{totalText ?? `${total.toLocaleString("en-IN")} total`}</Text>
      </View>
      <View style={styles.storageBar}>
        {parts.map((p, i) => (
          <View
            key={p.key}
            style={[styles.segment, { flex: p.value > 0 ? Math.max(p.value / denominator, 0.09) : 0, backgroundColor: p.color, marginLeft: i === 0 ? 0 : 2 }]}
          >
            {/* Tiny segments get a minimum width so their number stays readable. */}
            {p.value > 0 ? (
              <Text style={[styles.segmentText, p.textColor ? { color: p.textColor } : null]} numberOfLines={1} adjustsFontSizeToFit minimumFontScale={0.7}>
                {p.value.toLocaleString("en-IN")}
              </Text>
            ) : null}
          </View>
        ))}
      </View>
      <View style={styles.storageLegend}>
        {parts.map((p) => (
          <View key={p.key} style={styles.legendItem}>
            <View style={[styles.legendDot, { backgroundColor: p.color }]} />
            <Text style={styles.legendLabel} numberOfLines={1}>{p.label}</Text>
          </View>
        ))}
      </View>
      {footer && footer.length > 0 ? (
        <View style={styles.storageFooter}>
          {footer.map((f) => (
            <View key={f.label} style={styles.footerItem}>
              <Text style={styles.footerValue}>{f.value}</Text>
              <Text style={styles.footerLabel}>{f.label}</Text>
            </View>
          ))}
        </View>
      ) : null}
    </Wrapper>
  );
}


interface ShareBarProps {
  title: string;
  /** Shown top right, e.g. "3,517 boxes". */
  value: string;
  caption: string;
  /** 0-100: how much of the bar is filled. */
  percent: number;
  color?: string;
  onPress?: () => void;
}

/** One labelled bar for "this much of the whole" figures; a non-zero share always shows at least a sliver. */
export function ShareBar({ title, value, caption, percent, color = colors.warning, onPress }: ShareBarProps) {
  const Wrapper = onPress ? TouchableOpacity : View;
  const width = percent > 0 ? Math.max(3, Math.min(100, percent)) : 0;
  return (
    <Wrapper
      style={styles.share}
      {...(onPress ? { onPress, activeOpacity: 0.85, accessibilityRole: "button" as const } : {})}
      accessibilityLabel={`${title}: ${value}. ${caption}`}
    >
      <View style={styles.shareHead}>
        <Text style={styles.shareTitle} numberOfLines={1}>{title}</Text>
        <Text style={styles.shareValue}>{value}</Text>
      </View>
      <View style={styles.shareTrack}>
        <View style={[styles.shareFill, { width: `${width}%`, backgroundColor: color }]} />
      </View>
      <Text style={styles.shareCaption}>{caption}</Text>
    </Wrapper>
  );
}

interface TodayColumn {
  label: string;
  icon: IconName;
  value: string;
  detail: string;
  onPress?: () => void;
}

/** Today's inward and outward side by side in one card. */
export function TodayCard({ columns }: { columns: [TodayColumn, TodayColumn] }) {
  return (
    <View style={styles.today}>
      {columns.map((c, i) => {
        const Wrapper = c.onPress ? TouchableOpacity : View;
        return (
          <Wrapper
            key={c.label}
            style={[styles.todayCol, i === 0 && styles.todayDivider]}
            {...(c.onPress ? { onPress: c.onPress, activeOpacity: 0.8, accessibilityRole: "button" as const } : {})}
            accessibilityLabel={`${c.label}: ${c.value}. ${c.detail}`}
          >
            <View style={styles.todayHead}>
              <AppIcon name={c.icon} size={16} color={colors.primary} />
              <Text style={styles.todayLabel}>{c.label}</Text>
            </View>
            <Text style={styles.todayValue} numberOfLines={1} adjustsFontSizeToFit maxFontSizeMultiplier={1.2}>{c.value}</Text>
            <Text style={styles.todayDetail} numberOfLines={2}>{c.detail}</Text>
          </Wrapper>
        );
      })}
    </View>
  );
}

interface AttentionProps {
  label: string;
  /** Small second line under the label. */
  detail?: string;
  /** Count badge; omit for a plain link row. */
  value?: string;
  tone: "info" | "success" | "warning" | "danger" | "primary";
  icon: IconName;
  onPress: () => void;
  last?: boolean;
}

const attentionTone = lazyTheme(() => ({
  primary: { bg: colors.primarySoft, fg: colors.primary },
  info: { bg: colors.infoSoft, fg: colors.info },
  success: { bg: colors.successSoft, fg: colors.successText },
  warning: { bg: colors.warningSoft, fg: colors.warningText },
  danger: { bg: colors.dangerSoft, fg: colors.dangerText },
}));

/** One row of the "Needs your attention" list: icon, queue name and a count badge. */
export function AttentionRow({ label, detail, value, tone, icon, onPress, last }: AttentionProps) {
  const t = attentionTone[tone];
  return (
    <TouchableOpacity
      style={[styles.attention, !last && styles.attentionDivider]}
      activeOpacity={0.7}
      onPress={onPress}
      accessibilityRole="button"
      accessibilityLabel={value ? `${label}: ${value}${detail ? `, ${detail}` : ""}` : label}
    >
      <View style={[styles.attentionIcon, { backgroundColor: t.bg }]}>
        <AppIcon name={icon} size={18} color={t.fg} />
      </View>
      <View style={styles.attentionCopy}>
        <Text style={styles.attentionLabel} numberOfLines={1}>{label}</Text>
        {detail ? <Text style={styles.attentionDetail} numberOfLines={1}>{detail}</Text> : null}
      </View>
      {value ? (
        <View style={[styles.attentionCount, { backgroundColor: t.bg }]}>
          <Text style={[styles.attentionCountText, { color: t.fg }]}>{value}</Text>
        </View>
      ) : null}
      <AppIcon name="chevron-forward" size={16} color={colors.textMuted} />
    </TouchableOpacity>
  );
}

export interface ReportShortcut {
  key: string;
  title: string;
  icon: IconName;
  badge?: { count: number; tone: "warning" | "danger" };
  onPress: () => void;
}

/** Report shortcuts as a horizontally scrolling rail of cards, so the page stays short on a phone. */
export function ReportRail({ items }: { items: ReportShortcut[] }) {
  return (
    <View style={styles.rail}>
      {items.map((r) => {
        const showBadge = r.badge !== undefined && r.badge.count > 0;
        return (
          <TouchableOpacity
            key={r.key}
            style={styles.reportChip}
            activeOpacity={0.75}
            onPress={r.onPress}
            accessibilityRole="button"
            accessibilityLabel={showBadge ? `${r.title}, ${r.badge?.count} need attention` : r.title}
          >
            <View style={styles.reportIcon}>
              <AppIcon name={r.icon} size={18} color={colors.primary} />
            </View>
            <Text style={styles.reportText} numberOfLines={2}>{r.title}</Text>
            {showBadge && r.badge ? (
              <View style={[styles.reportBadge, { backgroundColor: r.badge.tone === "danger" ? colors.dangerSolid : colors.warningSolid }]}>
                <Text style={styles.reportBadgeText}>{r.badge.count > 99 ? "99+" : r.badge.count}</Text>
              </View>
            ) : null}
          </TouchableOpacity>
        );
      })}
    </View>
  );
}

const styles = themed(() => ({
  sectionHeader: { flexDirection: "row", alignItems: "flex-end", justifyContent: "space-between", marginTop: spacing.xl, marginBottom: spacing.md },
  sectionCopy: { flex: 1, paddingRight: spacing.md },
  sectionTitle: { ...typography.title, fontSize: 18, color: colors.textPrimary },
  sectionCaption: { ...typography.caption, color: colors.textMuted, marginTop: 2 },
  sectionAction: { ...typography.label, color: colors.primaryLink },

  heroShadow: { borderRadius: radius.xl, ...shadow.raised },
  hero: { borderRadius: radius.xl, padding: spacing.lg, flexDirection: "row", alignItems: "center", gap: spacing.lg },
  heroRing: { width: 112, height: 112, alignItems: "center", justifyContent: "center" },
  heroRingLabel: { position: "absolute", alignItems: "center", justifyContent: "center" },
  heroPercent: { fontSize: 22, fontWeight: "800", color: colors.textOnDarkPrimary },
  heroPercentCaption: { ...typography.caption, color: colors.textOnDarkMuted, marginTop: -1 },
  heroStats: { flex: 1, minWidth: 0 },
  heroKicker: { ...typography.label, color: colors.textOnDarkMuted, letterSpacing: 0.8 },
  heroPositions: { fontSize: 22, fontWeight: "800", color: colors.textOnDarkPrimary, marginTop: 4 },
  heroPositionsOf: { fontSize: 13, fontWeight: "500", color: colors.textOnDarkSecondary },
  heroDivider: { height: 1, backgroundColor: "rgba(255,255,255,0.14)", marginVertical: spacing.md },
  heroRow: { flexDirection: "row", gap: spacing.md },
  heroCol: { flex: 1, minWidth: 0 },
  heroStatValue: { fontSize: 17, fontWeight: "800", color: colors.textOnDarkPrimary },
  heroStatLabel: { ...typography.caption, color: colors.textOnDarkMuted, marginTop: 1 },

  actionRow: { flexDirection: "row", gap: spacing.sm, marginTop: spacing.md },
  action: {
    flex: 1,
    minHeight: 48,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: spacing.xs,
    borderRadius: radius.md,
    paddingHorizontal: spacing.sm,
    paddingVertical: spacing.sm,
  },
  actionPlain: { backgroundColor: colors.surface, borderWidth: 1, borderColor: colors.border, ...shadow.card },
  actionPrimary: { backgroundColor: colors.primary },
  actionText: { ...typography.label, flexShrink: 1, textAlign: "center", color: colors.textPrimary },
  actionTextPrimary: { color: colors.onSolid },


  storage: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, ...shadow.card },
  storageHead: { flexDirection: "row", justifyContent: "space-between", alignItems: "baseline", marginBottom: spacing.md },
  storageTitle: { ...typography.subtitle, color: colors.textPrimary },
  storageTotal: { ...typography.caption, color: colors.textMuted },
  storageBar: { flexDirection: "row", height: 44, borderRadius: radius.pill, overflow: "hidden", backgroundColor: colors.surfaceAlt },
  segment: { alignItems: "center", justifyContent: "center", paddingHorizontal: 4 },
  segmentText: { fontSize: 15, fontWeight: "800", color: colors.onSolid },
  storageLegend: { flexDirection: "row", flexWrap: "wrap", gap: spacing.md, marginTop: spacing.md },
  legendItem: { flexDirection: "row", alignItems: "center", gap: spacing.xs },
  legendDot: { width: 10, height: 10, borderRadius: 5 },
  legendCopy: { minWidth: 0 },
  legendLabel: { ...typography.caption, color: colors.textSecondary },
  legendValue: { fontSize: 15, fontWeight: "800", color: colors.textPrimary },
  storageFooter: { flexDirection: "row", gap: spacing.md, marginTop: spacing.md, paddingTop: spacing.md, borderTopWidth: 1, borderTopColor: colors.border },
  footerItem: { flex: 1 },
  footerValue: { fontSize: 20, fontWeight: "800", color: colors.textPrimary },
  footerLabel: { ...typography.caption, color: colors.textSecondary },


  share: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, marginTop: spacing.md, ...shadow.card },
  shareHead: { flexDirection: "row", alignItems: "baseline", justifyContent: "space-between", gap: spacing.sm },
  shareTitle: { ...typography.subtitle, flex: 1, color: colors.textPrimary },
  shareValue: { fontSize: 15, fontWeight: "800", color: colors.textPrimary },
  shareTrack: { height: 14, borderRadius: radius.pill, backgroundColor: colors.surfaceAlt, overflow: "hidden", marginTop: spacing.md },
  shareFill: { height: 14, borderRadius: radius.pill },
  shareCaption: { ...typography.caption, color: colors.textMuted, marginTop: spacing.sm },
  today: { flexDirection: "row", backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, ...shadow.card },
  todayCol: { flex: 1, padding: spacing.lg },
  todayDivider: { borderRightWidth: 1, borderRightColor: colors.border },
  todayHead: { flexDirection: "row", alignItems: "center", gap: spacing.xs },
  todayLabel: { ...typography.label, color: colors.textSecondary, textTransform: "uppercase", letterSpacing: 0.4 },
  todayValue: { fontSize: 30, fontWeight: "800", color: colors.textPrimary, marginTop: spacing.sm },
  todayDetail: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  attention: { flexDirection: "row", alignItems: "center", gap: spacing.md, paddingVertical: spacing.md },
  attentionDivider: { borderBottomWidth: 1, borderBottomColor: colors.border },
  attentionIcon: { width: 36, height: 36, borderRadius: radius.md, alignItems: "center", justifyContent: "center" },
  attentionCopy: { flex: 1, minWidth: 0 },
  attentionLabel: { ...typography.subtitle, color: colors.textPrimary },
  attentionDetail: { ...typography.caption, color: colors.textMuted, marginTop: 1 },
  attentionCount: { minWidth: 34, borderRadius: radius.pill, paddingHorizontal: spacing.sm, paddingVertical: 4, alignItems: "center" },
  attentionCountText: { fontSize: 14, fontWeight: "800" },

  rail: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  reportChip: {
    flexBasis: "48%",
    flexGrow: 1,
    flexDirection: "row",
    alignItems: "center",
    gap: spacing.sm,
    backgroundColor: colors.surface,
    borderRadius: radius.md,
    borderWidth: 1,
    borderColor: colors.border,
    padding: spacing.sm,
    minHeight: 54,
  },
  reportIcon: { width: 34, height: 34, borderRadius: radius.sm, backgroundColor: colors.primarySoft, alignItems: "center", justifyContent: "center" },
  reportText: { ...typography.label, flex: 1, color: colors.textPrimary },
  reportBadge: { minWidth: 22, height: 22, borderRadius: 11, paddingHorizontal: 5, alignItems: "center", justifyContent: "center" },
  reportBadgeText: { fontSize: 11, fontWeight: "800", color: colors.onSolid },
}));
