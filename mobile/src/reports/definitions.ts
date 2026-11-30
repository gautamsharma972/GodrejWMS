import type { Ionicons } from "@expo/vector-icons";
import type { BadgeTone } from "../components/ui/StatusBadge";
import { formatDateTime } from "../utils/status";

/** Every report the admin / head-supervisor app shows. One generic screen (app/reports/[key].tsx) renders any of them from
 * its definition: which filters it takes, how to read the response into cards, and which headline numbers to show. */

export type FilterKind = "dateRange" | "warehouse" | "search" | "status" | "overdue" | "kind" | "criteria";

export interface ReportField {
  label: string;
  value: string;
}

export interface ReportCard {
  key: string;
  title: string;
  subtitle?: string;
  badge?: { label: string; tone: BadgeTone };
  fields: ReportField[];
}

export interface ReportSummaryItem {
  label: string;
  value: string;
  tone?: "primary" | "success" | "warning" | "danger" | "info";
}

export interface ReportDef {
  key: string;
  title: string;
  subtitle: string;
  group: ReportGroup;
  icon: keyof typeof Ionicons.glyphMap;
  /** Path under /api/reports. */
  path: string;
  filters: FilterKind[];
  searchPlaceholder?: string;
  statusOptions?: { key: string; label: string }[];
  /** "criteria" reports (reservation lookup) need at least one of these typed values before they load. */
  criteria?: { key: string; label: string; numeric?: boolean }[];
  /** Server pages the result (operations); the screen loads more as the user scrolls. */
  paged?: boolean;
  exportable: boolean;
  /** Reads the response into cards. Typed loosely on purpose: the shapes are the server's report DTOs. */
  toCards: (data: unknown) => ReportCard[];
  toSummary?: (data: unknown) => ReportSummaryItem[];
}

export type ReportGroup =
  | "Operations"
  | "Inward"
  | "Pullout"
  | "Movement"
  | "Inventory"
  | "Needs attention"
  | "Stock lookups";

export const REPORT_GROUPS: ReportGroup[] = ["Operations", "Inward", "Pullout", "Movement", "Inventory", "Needs attention", "Stock lookups"];

// --- small helpers -------------------------------------------------------------------------------------------------

type Row = Record<string, unknown>;

const rows = (data: unknown): Row[] => (Array.isArray(data) ? (data as Row[]) : []);
const obj = (data: unknown): Row => (data && typeof data === "object" ? (data as Row) : {});

export function num(value: unknown, digits = 2): string {
  const n = typeof value === "number" ? value : Number(value);
  if (!Number.isFinite(n)) return "-";
  return n.toLocaleString("en-IN", { maximumFractionDigits: digits });
}

const str = (value: unknown): string => (value === null || value === undefined ? "" : String(value));
const when = (value: unknown): string => (value ? formatDateTime(String(value)) : "");

function fields(pairs: [string, string][]): ReportField[] {
  return pairs.filter(([, v]) => v !== "" && v !== "-").map(([label, value]) => ({ label, value }));
}

function pkm(value: unknown): string {
  const n = Number(value);
  if (!Number.isFinite(n) || n <= 0) return "";
  const y = Math.floor(n / 100);
  const m = n % 100;
  const names = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
  return `${names[m - 1] ?? m}|${y}`.toUpperCase();
}

function severityTone(severity: unknown): BadgeTone {
  const s = str(severity).toLowerCase();
  if (s.includes("error") || s.includes("critical") || s.includes("high")) return "danger";
  if (s.includes("warn") || s.includes("medium")) return "warning";
  return "info";
}

const humanise = (name: string) => name.replace(/([a-z])([A-Z])/g, "$1 $2");

export const OPERATIONS_KINDS: { key: string; label: string }[] = [
  "CurrentStock", "SkuStock", "LocationStock", "PkmStock", "InwardTransactions", "InwardDetails", "InwardPutaway", "PutawayDetails",
  "InwardExceptions", "OutwardTransactions", "PickingDetails", "PendingPicking", "OutwardShortages", "MovementRegister",
  "LocationHistory", "SkuHistory", "Ledger", "RackStock", "ZoneStock", "Capacity", "AvailableLocations", "RackLevel",
].map((key) => ({ key, label: humanise(key) }));

const exceptionCard = (r: Row, requested: string, done: string, doneLabel: string): ReportCard => ({
  key: `${r.transactionId}-${r.materialNumber}-${r.mfgMonthLabel ?? ""}`,
  title: str(r.referenceNumber),
  subtitle: `${str(r.materialNumber)} ${str(r.materialDescription)}`.trim(),
  badge: r.status !== undefined && r.status !== null ? { label: str(r.status), tone: "warning" } : undefined,
  fields: fields([
    ["Requested", num(r[requested])],
    [doneLabel, num(r[done])],
    ["Shortfall", num(r.shortfallBoxes)],
    ["PKM", str(r.mfgMonthLabel)],
    ["Created", when(r.createdAt)],
    ["Remarks", str(r.remarks)],
  ]),
});

// --- the definitions -----------------------------------------------------------------------------------------------

export const REPORTS: ReportDef[] = [
  {
    key: "operations",
    title: "Operations reports",
    subtitle: "Stock, inward, outward, movement and capacity",
    group: "Operations",
    icon: "analytics-outline",
    path: "operations",
    filters: ["kind", "warehouse", "search", "dateRange"],
    searchPlaceholder: "Search SKU, location, reference",
    paged: true,
    exportable: true,
    toCards: (data) =>
      rows(obj(data).items).map((r, i) => ({
        key: `${r.id}-${i}`,
        title: str(r.reference) || str(r.location) || str(r.sku) || str(r.rack) || str(r.zone) || "-",
        subtitle: str(r.description) || undefined,
        badge: r.status ? { label: str(r.status), tone: "info" } : undefined,
        fields: fields([
          ["Warehouse", str(r.warehouse)],
          ["Type", str(r.type)],
          ["Date", when(r.date)],
          ["SKU", str(r.sku)],
          ["Design", str(r.design)],
          ["PKM", pkm(r.pkm)],
          ["Location", str(r.location)],
          ["Zone", str(r.zone)],
          ["Source", str(r.source)],
          ["Destination", str(r.destination)],
          ["Quantity", Number(r.quantity) ? num(r.quantity) : ""],
          ["Requested", Number(r.requested) ? num(r.requested) : ""],
          ["Completed", Number(r.completed) ? num(r.completed) : ""],
          ["Pending", Number(r.pending) ? num(r.pending) : ""],
          ["Capacity", Number(r.capacity) ? num(r.capacity) : ""],
          ["Available", Number(r.available) ? num(r.available) : ""],
          ["In", Number(r.in) ? num(r.in) : ""],
          ["Out", Number(r.out) ? num(r.out) : ""],
          ["User", str(r.user)],
          ["Reason", str(r.reason)],
        ]),
      })),
    toSummary: (data) => [{ label: "Rows", value: num(obj(data).totalCount, 0) }],
  },

  // Inward
  {
    key: "inward-rejections",
    title: "Rejection reasons",
    subtitle: "Why GRNs were rejected",
    group: "Inward",
    icon: "close-circle-outline",
    path: "inward/rejection-reasons",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r, i) => ({
        key: `${i}-${str(r.reason)}`,
        title: str(r.reason) || "No reason given",
        fields: fields([["GRNs", num(r.grnCount, 0)], ["Requested boxes", num(r.totalRequestedBoxes)]]),
      })),
  },
  {
    key: "inward-turnaround",
    title: "Put-away turnaround",
    subtitle: "Time from GRN to confirmed put-away",
    group: "Inward",
    icon: "timer-outline",
    path: "inward/turnaround",
    filters: ["dateRange"],
    exportable: true,
    toSummary: (data) => {
      const d = obj(data);
      return [
        { label: "GRNs", value: num(d.grnCount, 0) },
        { label: "Confirmed", value: num(d.confirmedCount, 0), tone: "success" },
        { label: "Average (hrs)", value: num(d.averageHours, 1), tone: "info" },
        { label: "Median (hrs)", value: num(d.medianHours, 1), tone: "info" },
      ];
    },
    toCards: (data) =>
      rows(obj(data).rows).map((r) => ({
        key: str(r.id),
        title: str(r.referenceNumber),
        badge: r.turnaroundHours === null || r.turnaroundHours === undefined
          ? { label: "Pending", tone: "warning" }
          : { label: `${num(r.turnaroundHours, 1)} hrs`, tone: "success" },
        fields: fields([["Created", when(r.createdAt)], ["Confirmed", when(r.confirmedAt)]]),
      })),
  },
  {
    key: "inward-exceptions",
    title: "Inward exceptions",
    subtitle: "GRN lines that fell short",
    group: "Inward",
    icon: "warning-outline",
    path: "inward/exceptions",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) => rows(data).map((r) => exceptionCard(r, "requestedQuantityBoxes", "allocatedQuantityBoxes", "Allocated")),
  },

  // Pullout
  {
    key: "pullout-stock-age",
    title: "Stock age at pick",
    subtitle: "How old the stock was when it was picked",
    group: "Pullout",
    icon: "hourglass-outline",
    path: "pullout/stock-age",
    filters: ["dateRange"],
    exportable: true,
    toSummary: (data) => {
      const d = obj(data);
      return [
        { label: "Picks", value: num(d.pickCount, 0) },
        { label: "Average age (days)", value: num(d.averageAgeDays, 1), tone: "info" },
        { label: "Median age (days)", value: num(d.medianAgeDays, 1), tone: "info" },
      ];
    },
    toCards: (data) =>
      rows(obj(data).rows).map((r, i) => ({
        key: `${r.transactionId}-${i}`,
        title: str(r.referenceNumber),
        subtitle: `${str(r.materialNumber)} ${str(r.materialDescription)}`.trim(),
        badge: { label: `${num(r.ageDays, 0)} days`, tone: Number(r.ageDays) > 180 ? "warning" : "neutral" },
        fields: fields([
          ["Location", str(r.locationCode)],
          ["PKM", str(r.mfgMonthLabel)],
          ["Boxes", num(r.quantityBoxes)],
          ["Created", when(r.createdAt)],
        ]),
      })),
  },
  {
    key: "pullout-utilization",
    title: "Pick location utilization",
    subtitle: "Which zones and location types picks come from",
    group: "Pullout",
    icon: "grid-outline",
    path: "pullout/location-utilization",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r, i) => ({
        key: `${i}-${str(r.zoneCode)}-${str(r.locationTypeCode)}`,
        title: str(r.zoneName) || str(r.zoneCode),
        subtitle: str(r.locationTypeName),
        fields: fields([["Picks", num(r.pickCount, 0)], ["Boxes", num(r.totalQuantityBoxes)]]),
      })),
  },
  {
    key: "pullout-exceptions",
    title: "Pullout exceptions",
    subtitle: "Orders that could not be fully picked",
    group: "Pullout",
    icon: "warning-outline",
    path: "pullout/exceptions",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) => rows(data).map((r) => exceptionCard(r, "requestedQuantityBoxes", "pickedQuantityBoxes", "Picked")),
  },

  // Movement
  {
    key: "movement-reasons",
    title: "Movement reasons",
    subtitle: "Why stock was moved",
    group: "Movement",
    icon: "swap-horizontal-outline",
    path: "movement/reasons",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r) => ({
        key: str(r.reasonId),
        title: str(r.reasonName) || str(r.reasonCode),
        fields: fields([["Movements", num(r.movementCount, 0)], ["Boxes", num(r.totalQuantityBoxes)]]),
      })),
  },
  {
    key: "movement-by-user",
    title: "Movement by user",
    subtitle: "Who moved how much",
    group: "Movement",
    icon: "people-outline",
    path: "movement/by-user",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r, i) => ({
        key: `${i}-${str(r.userName)}`,
        title: str(r.userName) || "Unknown user",
        fields: fields([["Movements", num(r.movementCount, 0)], ["Boxes", num(r.totalQuantityBoxes)]]),
      })),
  },
  {
    key: "movement-churn",
    title: "Location churn",
    subtitle: "Locations with the most moves in and out",
    group: "Movement",
    icon: "repeat-outline",
    path: "movement/location-churn",
    filters: ["dateRange"],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r) => ({
        key: str(r.locationCode),
        title: str(r.locationCode),
        badge: { label: `${num(r.totalMoves, 0)} moves`, tone: "info" },
        fields: fields([
          ["Moves out", num(r.movesOut, 0)],
          ["Moves in", num(r.movesIn, 0)],
          ["Boxes out", num(r.quantityMovedOut)],
          ["Boxes in", num(r.quantityMovedIn)],
        ]),
      })),
  },

  // Inventory
  {
    key: "inventory-aging",
    title: "Inventory aging",
    subtitle: "Stock by age bucket",
    group: "Inventory",
    icon: "calendar-outline",
    path: "inventory/aging",
    filters: [],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r, i) => ({
        key: `${i}-${str(r.ageBucket)}-${str(r.movementTypeName)}`,
        title: str(r.ageBucket),
        subtitle: str(r.movementTypeName),
        fields: fields([["Batches", num(r.batchCount, 0)], ["Boxes", num(r.totalBoxes)]]),
      })),
  },
  {
    key: "inventory-utilization",
    title: "Utilization by zone",
    subtitle: "How full each zone is",
    group: "Inventory",
    icon: "pie-chart-outline",
    path: "inventory/utilization",
    filters: [],
    exportable: true,
    toCards: (data) =>
      rows(obj(data).byZone).map((r, i) => ({
        key: `${i}-${str(r.zoneCode)}`,
        title: str(r.zoneName) || str(r.zoneCode),
        badge: {
          label: `${num(r.occupancyPercent, 1)}% full`,
          tone: Number(r.occupancyPercent) >= 90 ? "danger" : Number(r.occupancyPercent) >= 70 ? "warning" : "success",
        },
        fields: fields([
          ["Locations", num(r.locationCount, 0)],
          ["Capacity", num(r.capacityBoxes)],
          ["Occupied", num(r.occupiedBoxes)],
        ]),
      })),
  },
  {
    key: "inventory-valuation",
    title: "Inventory valuation",
    subtitle: "Stock value by material",
    group: "Inventory",
    icon: "cash-outline",
    path: "inventory/valuation",
    filters: ["search"],
    searchPlaceholder: "Search material number or description",
    exportable: true,
    toSummary: (data) => [
      { label: "Materials", value: num(rows(data).length, 0) },
      { label: "Total value", value: `₹${num(rows(data).reduce((sum, r) => sum + Number(r.totalValue || 0), 0), 0)}`, tone: "success" },
    ],
    toCards: (data) =>
      rows(data).map((r) => ({
        key: str(r.materialId),
        title: str(r.materialNumber),
        subtitle: str(r.materialDescription),
        fields: fields([
          ["Design", str(r.designType)],
          ["Season", str(r.seasonName)],
          ["Boxes", num(r.totalBoxes)],
          ["Value", `₹${num(r.totalValue, 0)}`],
        ]),
      })),
  },

  // Needs attention
  {
    key: "pending-confirmation",
    title: "Pending confirmation",
    subtitle: "GRNs and pick-lists waiting on someone",
    group: "Needs attention",
    icon: "time-outline",
    path: "pending-confirmation",
    filters: ["warehouse", "overdue"],
    exportable: true,
    toSummary: (data) => {
      const d = obj(data);
      return [
        { label: "Overdue", value: num(d.overdueCount, 0), tone: Number(d.overdueCount) > 0 ? "danger" : "success" },
        { label: "Inward boxes waiting", value: num(d.waitingInwardBoxes), tone: "info" },
        { label: "Pullout boxes waiting", value: num(d.waitingPulloutBoxes), tone: "info" },
      ];
    },
    toCards: (data) =>
      rows(obj(data).rows).map((r) => ({
        key: `${str(r.kind)}-${str(r.id)}`,
        title: str(r.referenceNumber),
        subtitle: str(r.kind),
        badge: r.isOverdue ? { label: "Overdue", tone: "danger" } : { label: str(r.status) || "Waiting", tone: "warning" },
        fields: fields([
          ["Warehouse", str(r.warehouseCode)],
          ["Since", when(r.since)],
          ["Age (hrs)", num(r.ageHours, 1)],
          ["Waiting boxes", num(r.waitingBoxes)],
          ["Awaiting confirm", num(r.awaitingConfirmCount, 0)],
          ["Pick reserved", num(r.pickReservedBoxes)],
        ]),
      })),
  },
  {
    key: "reconciliation",
    title: "Stock reconciliation",
    subtitle: "Where stock and records disagree",
    group: "Needs attention",
    icon: "git-compare-outline",
    path: "reconciliation",
    filters: ["warehouse"],
    exportable: true,
    toSummary: (data) => {
      const d = obj(data);
      return [
        { label: "Issues", value: num(rows(d.issues).length, 0), tone: rows(d.issues).length > 0 ? "danger" : "success" },
        { label: "Batches checked", value: num(d.batchesChecked, 0) },
        { label: "GRN lines checked", value: num(d.grnLinesChecked, 0) },
      ];
    },
    toCards: (data) =>
      rows(obj(data).issues).map((r, i) => ({
        key: `${i}-${str(r.check)}-${str(r.reference)}`,
        title: str(r.check),
        subtitle: [str(r.reference), str(r.location)].filter(Boolean).join(" · "),
        badge: { label: str(r.severity) || "Issue", tone: severityTone(r.severity) },
        fields: fields([
          ["Material", str(r.materialNumber)],
          ["PKM", str(r.pkm)],
          ["Expected", num(r.expected)],
          ["Actual", num(r.actual)],
          ["Detail", str(r.detail)],
        ]),
      })),
  },
  {
    key: "unposted-orders",
    title: "Unposted orders",
    subtitle: "Orders that never reached stock",
    group: "Needs attention",
    icon: "document-outline",
    path: "unposted-orders",
    filters: [],
    exportable: true,
    toCards: (data) =>
      rows(data).map((r) => ({
        key: `${str(r.kind)}-${str(r.id)}`,
        title: str(r.referenceNumber),
        subtitle: str(r.kind),
        fields: fields([
          ["Warehouse", str(r.warehouseCode)],
          ["Lines", num(r.lines, 0)],
          ["Boxes", num(r.boxes)],
          ["Created", when(r.createdAt)],
          ["Reason", str(r.reason)],
        ]),
      })),
  },

  // Stock lookups
  {
    key: "material-stock",
    title: "Material stock",
    subtitle: "Stock by material and PKM",
    group: "Stock lookups",
    icon: "cube-outline",
    path: "material-stock",
    filters: ["warehouse", "search", "status"],
    searchPlaceholder: "Search material number or description",
    statusOptions: [
      { key: "", label: "All" },
      { key: "IN-STOCK", label: "In stock" },
      { key: "GIT-IN", label: "GIT in" },
      { key: "GIT-OUT", label: "GIT out" },
    ],
    exportable: true,
    toSummary: (data) => [
      { label: "Rows", value: num(rows(data).length, 0) },
      { label: "Boxes", value: num(rows(data).reduce((s, r) => s + Number(r.boxQuantity || 0), 0), 0), tone: "info" },
    ],
    toCards: (data) =>
      rows(data).map((r, i) => ({
        key: `${i}-${str(r.materialCode)}-${str(r.pkm)}`,
        title: str(r.materialCode),
        subtitle: str(r.materialDescription),
        fields: fields([
          ["PKM", pkm(r.pkm) || str(r.pkm)],
          ["MRP", `₹${num(r.mrp)}`],
          ["Boxes", num(r.boxQuantity)],
          ["In stock", num(r.inStockBoxes)],
          ["GIT in", Number(r.gitInBoxes) ? num(r.gitInBoxes) : ""],
          ["GIT out", Number(r.gitOutBoxes) ? num(r.gitOutBoxes) : ""],
        ]),
      })),
  },
  {
    key: "location-stock",
    title: "Location stock",
    subtitle: "What is in each location",
    group: "Stock lookups",
    icon: "location-outline",
    path: "location-stock",
    filters: ["warehouse", "search", "status"],
    searchPlaceholder: "Search location or material",
    statusOptions: [
      { key: "", label: "All" },
      { key: "IN-STOCK", label: "In stock" },
      { key: "GIT-IN", label: "GIT in" },
      { key: "GIT-OUT", label: "GIT out" },
    ],
    exportable: true,
    toSummary: (data) => [
      { label: "Rows", value: num(rows(data).length, 0) },
      { label: "Boxes", value: num(rows(data).reduce((s, r) => s + Number(r.stockQty || 0), 0), 0), tone: "info" },
    ],
    toCards: (data) =>
      rows(data).map((r, i) => ({
        key: `${i}-${str(r.locationCode)}-${str(r.materialCode)}-${str(r.pkm)}`,
        title: str(r.locationCode),
        subtitle: r.materialCode ? `${str(r.materialCode)} ${str(r.materialDescription)}`.trim() : "Empty",
        badge: r.materialCode ? undefined : { label: "Empty", tone: "neutral" },
        fields: fields([
          ["AOP", str(r.aopDescription)],
          ["Design", str(r.designType)],
          ["PKM", pkm(r.pkm) || str(r.pkm)],
          ["Boxes", Number(r.stockQty) ? num(r.stockQty) : ""],
          ["Capacity", r.capacity === null || r.capacity === undefined ? "" : num(r.capacity)],
          ["GIT in", Number(r.gitInQty) ? num(r.gitInQty) : ""],
          ["GIT out", Number(r.gitOutQty) ? num(r.gitOutQty) : ""],
        ]),
      })),
  },
  {
    key: "reservation-lookup",
    title: "Reservation lookup",
    subtitle: "Is a material or location already reserved?",
    group: "Stock lookups",
    icon: "bookmark-outline",
    path: "reservations",
    filters: ["criteria"],
    criteria: [
      { key: "materialCode", label: "Material code", numeric: true },
      { key: "locationCode", label: "Location" },
      { key: "grnReference", label: "GRN reference" },
      { key: "pickReference", label: "Pick reference" },
    ],
    exportable: false,
    toSummary: (data) => {
      const d = obj(data);
      return [
        { label: "GRN rows", value: num(rows(d.inbound).length, 0), tone: "info" },
        { label: "Pick rows", value: num(rows(d.outbound).length, 0), tone: "warning" },
      ];
    },
    toCards: (data) => {
      const d = obj(data);
      const inbound = rows(d.inbound).map((r, i) => ({
        key: `in-${str(r.transactionId)}-${i}`,
        title: str(r.grnNumber),
        subtitle: `${str(r.materialCode)} ${str(r.materialDescription)}`.trim(),
        badge: { label: r.isConfirmed ? "GRN · confirmed" : "GRN · reserved", tone: (r.isConfirmed ? "success" : "info") as BadgeTone },
        fields: fields([
          ["Location", str(r.locationCode)],
          ["PKM", pkm(r.mfgMonth) || str(r.mfgMonth)],
          ["Boxes", num(r.quantityBoxes)],
          ["Vehicle", str(r.vehicleNumber)],
          ["Created", when(r.createdAt)],
        ]),
      }));
      const outbound = rows(d.outbound).map((r, i) => ({
        key: `out-${str(r.transactionId)}-${i}`,
        title: str(r.pickReference),
        subtitle: `${str(r.materialCode)} ${str(r.materialDescription)}`.trim(),
        badge: { label: r.isConfirmed ? "Pick · confirmed" : "Pick · suggested", tone: (r.isConfirmed ? "success" : "warning") as BadgeTone },
        fields: fields([
          ["Location", str(r.locationCode)],
          ["PKM", pkm(r.mfgMonth) || str(r.mfgMonth)],
          ["Boxes", num(r.quantityBoxes)],
          ["Destination", str(r.destination)],
          ["Vehicle", str(r.vehicleNumber)],
          ["Created", when(r.createdAt)],
        ]),
      }));
      return [...inbound, ...outbound];
    },
  },
];

export function findReport(key: string | undefined): ReportDef | undefined {
  return REPORTS.find((r) => r.key === key);
}
