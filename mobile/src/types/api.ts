// Mirrors the JSON shapes returned by GodrejWMS.PickersApi (src/GodrejWMS.PickersApi), which are
// thin wrappers around the same MediatR DTOs the Blazor app uses. Field names/casing match exactly
// what System.Text.Json's default camelCase output produces for the C# records.

export interface LoginResponse {
  accessToken: string;
  expiresAt: string;
  userId: string;
  fullName: string;
  roles: string[];
  permissions: string[];
}

export interface WarehouseOption {
  id: number;
  code: string;
  name: string;
}

export interface PaginatedList<T> {
  items: T[];
  pageNumber: number;
  totalPages: number;
  totalCount: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
}

export interface MaterialDto {
  id: number;
  materialNumber: number;
  description: string;
  designType: string;
  packSize: number;
  mrpPrice: number;
  isActive: boolean;
}

// AllocationStatus enum from GodrejWMS.Domain.Enums.AllocationStatus
export const AllocationStatus = {
  Fulfilled: 0,
  Partial: 1,
  Failed: 2,
  /** A line of a pending (uploaded, not initiated) order: allocated at Initiate Unloading / Initiate Loading. */
  Pending: 3,
} as const;
// The const object and the union type deliberately share a name (enum-like pattern).
// eslint-disable-next-line @typescript-eslint/no-redeclare
export type AllocationStatus = (typeof AllocationStatus)[keyof typeof AllocationStatus];

export interface InwardAllocationLineDto {
  locationCode: string;
  quantityBoxes: number;
  reason?: string | null;
  isConfirmed: boolean;
  putawayId?: number | null;
}

export interface InwardLineResultDto {
  materialNumber: number;
  materialDescription: string;
  mfgMonthLabel: string;
  requestedQuantityBoxes: number;
  allocatedQuantityBoxes: number;
  status: AllocationStatus;
  remarks?: string | null;
  allocatedTo: InwardAllocationLineDto[];
  isConfirmed: boolean;
}

export interface InwardUnsavedLineDto {
  codeText: string;
  quantityBoxes: number;
  kind: number;
  reason: string;
  sourceRow?: number | null;
  description?: string | null;
}

export interface InwardResultDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  lines: InwardLineResultDto[];
  isConfirmed: boolean;
  isRejected: boolean;
  vehicleNumber?: string | null;
  lrNumber?: string | null;
  uploadHeaderJson?: string | null;
  receivedFrom?: string | null;
  unsavedLines?: InwardUnsavedLineDto[] | null;
  /** True for the result of an upload: the GRN is in Pending Inward until Initiate Unloading. */
  isPending?: boolean;
}

export interface InwardHistoryDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  lineCount: number;
  totalQuantityBoxes: number;
  status: AllocationStatus;
  isConfirmed: boolean;
  isRejected: boolean;
  isPkmless: boolean;
  vehicleNumber?: string | null;
  lrNumber?: string | null;
  locationCount: number;
  submittedLocationCount: number;
  /** Boxes uploaded on the inbound: totalQuantityBoxes (good boxes put away) is measured against this. */
  inboundBoxes?: number;
  /** Boxes recorded as damage / shortage / mismatch. */
  recordedBoxes?: number;
  /** Extra material recorded beyond the inbound volume. */
  excessBoxes?: number;
}

export interface InwardPutawayDto {
  locationCode: string;
  quantityBoxes: number;
  isConfirmed: boolean;
  id: number;
  reason?: string | null;
  overrideReason?: string | null;
  confirmedAt?: string | null;
  confirmedByUserName?: string | null;
  excludedLocation?: string | null;
  palletPositionId: number;
  isPickerPlaced: boolean;
  isExcludedLocked: boolean;
  /** The location is an auto-generated virtual overflow location. */
  isVirtual?: boolean;
  /** Shelf location originally allocated (shown on already-picked rows that display as GIT). */
  plannedLocationCode?: string | null;
}

export const InwardVarianceType = { Damage: 1, Shortage: 2, Mismatch: 3, Excess: 4 } as const;
export type InwardVarianceTypeValue = (typeof InwardVarianceType)[keyof typeof InwardVarianceType];

/** A damage / shortage / mismatch / excess record a supervisor made against a GRN while reviewing the put-away. */
export interface InwardVarianceDto {
  id: number;
  type: InwardVarianceTypeValue;
  materialNumber: number;
  materialDescription: string;
  mfgMonthLabel: string;
  locationCode: string;
  quantityBoxes: number;
  remarks: string;
  createdByUserName?: string | null;
  createdAt: string;
  /** Mismatch: the material / PKM that actually arrived. */
  actualMaterialNumber?: number | null;
  actualMfgMonthLabel?: string | null;
  /** Damage / mismatch put in another location: the put-away's own cell (locationCode is where the boxes are now). */
  fromLocationCode?: string | null;
}

export interface RecordExcessMaterialResult {
  saved: boolean;
  warning?: string | null;
  record?: InwardVarianceDto | null;
}

export interface InwardDetailLineDto {
  materialNumber: number;
  materialDescription: string;
  designType: string;
  mfgMonthLabel: string;
  requestedQuantityBoxes: number;
  allocatedQuantityBoxes: number;
  status: AllocationStatus;
  remarks?: string | null;
  putaways: InwardPutawayDto[];
  /** Boxes recorded as damage / shortage / mismatch against this line (accounted for, neither put away nor missing). */
  varianceBoxes?: number;
  /** The material's brand code, for the Picker Put-away brand filter. */
  brandCode?: string | null;
}

export interface InwardDetailDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  lines: InwardDetailLineDto[];
  isConfirmed: boolean;
  isRejected: boolean;
  rejectedAt?: string | null;
  rejectedByUserName?: string | null;
  rejectionReason?: string | null;
  vehicleNumber?: string | null;
  lrNumber?: string | null;
  uploadHeaderJson?: string | null;
  receivedFrom?: string | null;
  unsavedLines?: InwardUnsavedLineDto[] | null;
  /** Set when the GRN's stock was posted to inventory on upload: the picker only confirms or changes each location. */
  postedAt?: string | null;
  /** Damage / shortage / mismatch / excess records a supervisor made against this GRN. */
  variances?: InwardVarianceDto[] | null;
  /** Uploaded but not started: nothing in stock until Initiate Unloading. */
  isPending?: boolean;
  /** Unloading Completed was done: the GRN can no longer be rejected. */
  unloadingCompleted?: boolean;
  initiatedAt?: string | null;
  initiatedByUserName?: string | null;
}

export const InwardSheetImportStatus = {
  Created: 0,
  SkippedNotOrderSheet: 1,
  SkippedNoData: 2,
  SkippedMissingPkm: 3,
  SkippedDuplicateReference: 4,
  SkippedDuplicateLrVehicleSource: 5,
  Error: 6,
} as const;
// eslint-disable-next-line @typescript-eslint/no-redeclare
export type InwardSheetImportStatus = (typeof InwardSheetImportStatus)[keyof typeof InwardSheetImportStatus];

export interface InwardSkippedLine {
  materialNumber: number;
  mfgMonthLabel: string;
  requestedQuantityBoxes: number;
  allocatedQuantityBoxes: number;
  reason: string;
}

export interface InwardSheetImportOutcome {
  sheetName: string;
  status: InwardSheetImportStatus;
  referenceNumber?: string | null;
  message: string;
  skippedLines?: InwardSkippedLine[] | null;
}

export interface PalletPositionStockDto {
  materialNumber: number;
  materialDescription: string;
  designType: string;
  mfgMonthLabel: string;
  stockSubtypeCode: string;
  stockSubtypeName: string;
  quantityBoxes: number;
}

export interface PalletPositionDto {
  id: number;
  rackId: number;
  locationCode: string;
  flatLabel?: string | null;
  column: number;
  level: number;
  locationTypeCode: string;
  locationTypeName: string;
  locationSubtypeCode: string;
  locationSubtypeName: string;
  zoneTypeCode: string;
  zoneTypeName: string;
  maxPallets: number;
  capacityBoxes?: number | null;
  occupiedBoxes: number;
  freeBoxes?: number | null;
  isFull: boolean;
  isActive: boolean;
  stock: PalletPositionStockDto[];
  /** Floor (mixed-material) locations only: pallets in use. Older servers do not send it. */
  palletsUsed?: number | null;
}

// Request shapes - field names must match the C# command records exactly (System.Text.Json binds
// minimal-API JSON bodies by property name, case-insensitively, but we keep camelCase for clarity).
export interface SubmitInwardWithoutPkmLine {
  materialCode: number;
  quantityBoxes: number;
  description?: string | null;
}

export interface SubmitInwardWithoutPkmRequest {
  lines: SubmitInwardWithoutPkmLine[];
  warehouseId: number;
  vehicleNumber?: string | null;
  lrNumber?: string | null;
  receivedFrom?: string | null;
}

export interface PutawayPkmAssignment {
  putawayId: number;
  mfgMonthText: string;
}

export interface AssignInwardPutawayPkmRequest {
  referenceNumber: string;
  assignments: PutawayPkmAssignment[];
}

export interface ApiFieldErrors {
  errors: Record<string, string[]>;
  detail?: string;
}

// --- Floor Supervisor: Inward putaway edit/confirm ---

export interface InwardPalletChangeOptionDto {
  id: number;
  locationCode: string;
  locationSubtypeId: number;
  locationSubtypeCode: string;
  locationSubtypeName: string;
  zoneTypeId: number;
  zoneTypeCode: string;
  zoneTypeName: string;
  distancePriority: number;
  capacityBoxes: number;
  occupiedBoxes: number;
  freeBoxes: number;
  isCurrent: boolean;
  hasOpenPick?: boolean;
  /** Optional: older servers do not send these. palletsUsed is set for floor (mixed-material) locations only. */
  locationTypeName?: string;
  maxPallets?: number;
  palletsUsed?: number | null;
}

export interface ChangeInwardPutawayLocationRequest {
  newPalletPositionId: number;
  reason?: string | null;
  quantityBoxes?: number | null;
}

// --- Floor Supervisor: Pullout (outward) queue, edit pick location, confirm ---

export interface PulloutLoadingSheetFieldsDto {
  transportName?: string | null;
  vehicleNumber?: string | null;
  gateNumber?: string | null;
  driverNumber?: string | null;
  planTime?: string | null;
  dateText?: string | null;
  startTime?: string | null;
  endTime?: string | null;
  weightText?: string | null;
  volumeText?: string | null;
}

export interface PulloutPickDto {
  locationCode: string;
  mfgMonthLabel: string;
  quantityBoxes: number;
  overrideReason?: string | null;
  /** Set on persisted allocated picks that the picker confirms on the floor. */
  pickId?: number;
  palletPositionId?: number;
  isVirtual?: boolean;
  pickedAt?: string | null;
  pickedQuantityBoxes?: number | null;
  /** The remainder move the picker chose; it is only carried out when the pick-list is confirmed. */
  moveToPalletPositionId?: number | null;
  moveToLocationCode?: string | null;
  moveQuantityBoxes?: number | null;
  /** The move above was already made in stock and is final; a later submit can move more boxes, it never undoes this one. */
  moveApplied?: boolean;
  /** Of quantityBoxes, boxes taken from an inward GRN still being unloaded / put away: they may not be on the shelf at locationCode yet. */
  onVehicleBoxes?: number;
}

/** A posted pullout or legacy allocated draft with picks to confirm (GET /api/pullout/picker/queue). */
export interface PickerPulloutDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  destination?: string | null;
  vehicleNumber?: string | null;
  driverNumber?: string | null;
  lineCount: number;
  pickCount: number;
  pickedCount: number;
  totalBoxes: number;
  virtualPickCount: number;
}

/** What is available at a pick's location after accounting for any applicable reservation. */
export interface PickRemainderDto {
  pickId: number;
  locationCode: string;
  plannedBoxes: number;
  remainingBoxes: number;
  isPicked: boolean;
}

export interface RelocationSuggestionDto {
  palletPositionId: number;
  locationCode: string;
  level: number;
  isVirtual: boolean;
  spareBoxes: number;
  reason: string;
  /** Optional: older servers do not send these. palletsUsed is set for floor (mixed-material) locations only. */
  locationTypeName?: string;
  maxPallets?: number;
  palletsUsed?: number | null;
}

export interface ConfirmPickRequest {
  pickedQuantityBoxes: number;
  moveRemaining?: { destinationPalletPositionId: number; quantityBoxes: number } | null;
  /** Submit again after a warning (for example: the destination would be over capacity); overrideReason is then required. */
  acknowledgeWarning?: boolean;
  overrideReason?: string | null;
  /** moveRemaining is a new move of the boxes at the location now (adds to a move already made for this pick, never repeats it). */
  moveIsNew?: boolean;
}

export interface ConfirmPickResult {
  referenceNumber: string;
  pickedBoxes: number;
  returnedToStockBoxes: number;
  movedBoxes: number;
  remainingAtSourceBoxes: number;
  destinationLocationCode?: string | null;
  /** Boxes picked beyond the allocation; deducted from the location's stock when the pick is submitted. */
  additionalBoxes?: number;
  /** Set when nothing was saved: show it, ask for a reason, and submit again with acknowledgeWarning. */
  warning?: string | null;
}

export interface PulloutHistoryDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  lineCount: number;
  totalQuantityBoxes: number;
  status: AllocationStatus;
  isConfirmed: boolean;
  isRejected: boolean;
  destination?: string | null;
  vehicleNumber?: string | null;
}

export interface PulloutDetailLineDto {
  materialNumber: number;
  materialDescription: string;
  requestedQuantityBoxes: number;
  pickedQuantityBoxes: number;
  status: AllocationStatus;
  remarks?: string | null;
  picks: PulloutPickDto[];
  plantName?: string | null;
  priority?: string | null;
}

// Shape returned by the pullout submit/change-location/confirm endpoints - narrower than
// PulloutDetailDto below (no Id/IsConfirmed/IsRejected; those only exist once the detail is
// fetched back via GET /api/pullout/{id}).
export interface PulloutResultLineDto {
  materialNumber: number;
  materialDescription: string;
  requestedQuantityBoxes: number;
  pickedQuantityBoxes: number;
  status: AllocationStatus;
  remarks?: string | null;
  picks: PulloutPickDto[];
  plantName?: string | null;
  priority?: string | null;
}

export interface PulloutResultDto {
  referenceNumber: string;
  createdAt: string;
  lines: PulloutResultLineDto[];
  headerFields?: PulloutLoadingSheetFieldsDto | null;
  warehouseAddress?: string | null;
  isPending?: boolean;
  id?: number;
}

export interface PulloutDetailDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  lines: PulloutDetailLineDto[];
  isConfirmed: boolean;
  isRejected: boolean;
  rejectedAt?: string | null;
  rejectedByUserName?: string | null;
  rejectionReason?: string | null;
  headerFields?: PulloutLoadingSheetFieldsDto | null;
  warehouseAddress?: string | null;
  /** The pick-list is confirmed (older confirmed pullout, or a posted one the picker confirmed). isConfirmed only says stock was posted. */
  pickingConfirmed?: boolean;
  /** Uploaded but not started: no stock taken until Initiate Loading. */
  isPending?: boolean;
  initiatedAt?: string | null;
  initiatedByUserName?: string | null;
  /** Refresh Pick can re-choose picks the picker has not submitted. */
  canRefreshPick?: boolean;
}

export interface PulloutPickChangeOptionDto {
  palletPositionId: number;
  locationCode: string;
  mfgMonthLabel: string;
  stockBoxes: number;
  availableBoxes: number;
  isCurrent: boolean;
  /** Taking from this cell skips older stock still available (FIFO): a reason is then required. */
  breaksFifo?: boolean;
}

/** A location holding Good stock of a material that a supervisor can add to an open pick-list (oldest PKM first). */
export interface PulloutAddOptionDto {
  palletPositionId: number;
  locationCode: string;
  mfgMonthLabel: string;
  quantityBoxes: number;
  isVirtual: boolean;
  /** Picking from a newer PKM than the oldest in stock breaks FIFO: a reason is then required. */
  breaksFifo: boolean;
}

export interface AddPulloutPickResult {
  referenceNumber: string;
  locationCode: string;
  addedBoxes: number;
  breaksFifo: boolean;
}

export interface PulloutPickSource {
  palletPositionId: number;
  mfgMonthLabel: string;
  quantityBoxes: number;
}

export interface ChangePulloutPickLocationRequest {
  referenceNumber: string;
  materialNumber: number;
  currentLocationCode: string;
  mfgMonthLabel: string;
  sources: PulloutPickSource[];
  reason: string;
}

// --- Picker Put-away: confirm/change qty, PKM and location for pending GRN locations ---
// Mirrors src/GodrejWMS.Web/Components/Pages/InwardPicker/Index.razor (route /inward-picker),
// gated on Inward.AssignPkm - the same permission the Pickers role already has.

export interface AopLocationOptionDto {
  id: number;
  warehouseId: number;
  warehouseCode: string;
  rackId: number;
  rackCode: string;
  column: number;
  level: number;
  locationCode: string;
  locationTypeName?: string;
}

export interface PickerPlaceInwardPutawayRequest {
  quantityBoxes: number;
  mfgMonthText?: string | null;
  newPalletPositionId?: number | null;
  excludedLocation?: string | null;
  acknowledgeWarning?: boolean;
  /** Why a warning (full location, storage rule) was overridden; required by the app before "Submit anyway". */
  overrideReason?: string | null;
}

export interface PickerPlaceInwardPutawayResult {
  saved: boolean;
  warning?: string | null;
  needsReason?: boolean;
}


// ---- Cycle Count (enums are serialised as numbers)

export const CycleCountBatchStatus = { Scheduled: 1, InProgress: 2, Extended: 3, PartiallyClosed: 4, PendingReview: 5, Closed: 6, Dropped: 7 } as const;
export const CycleCountRackStatus = { Open: 1, Submitted: 2, Excluded: 3 } as const;
export const CycleCountCardState = { Pending: 1, Verified: 2, Corrected: 3 } as const;

export interface CycleCountRackDto {
  rackCode: string;
  status: number;
  totalCards: number;
  completedCards: number;
  pendingCards: number;
  submittedByUserName: string | null;
  submittedAt: string | null;
  includesDamageStock: boolean;
  rackName: string;
  firstLocation: string | null;
  lastLocation: string | null;
}

export interface CycleCountBatchDto {
  id: number;
  batchNumber: string;
  warehouseId: number;
  warehouseName: string;
  scheduleFrom: string;
  scheduleTo: string;
  status: number;
  cardsGenerated: boolean;
  racks: CycleCountRackDto[];
  totalLocations: number;
  totalCards: number;
  completedCards: number;
  pendingCards: number;
  completionPercent: number;
}

export interface CycleCountLocationDto {
  palletPositionId: number;
  locationCode: string;
  totalCards: number;
  pendingCards: number;
}

export interface CycleCountCardDto {
  id: number;
  rackCode: string;
  palletPositionId: number;
  locationCode: string;
  systemMaterialId: number | null;
  systemMaterialNumber: number | null;
  systemDescription: string | null;
  systemPkm: string | null;
  systemQuantityBoxes: number;
  systemStockSubtypeId: number;
  physicalMaterialId: number | null;
  physicalMaterialNumber: number | null;
  physicalDescription: string | null;
  physicalPkm: string | null;
  physicalQuantityBoxes: number | null;
  physicalStockSubtypeId: number | null;
  differenceBoxes: number | null;
  state: number;
  isExtra: boolean;
  isExcluded: boolean;
  isSubmitted: boolean;
  countedByUserName: string | null;
  countedAt: string | null;
  isCompleted: boolean;
  isDiscrepancy: boolean;
  stockType: string;
  /** systemQuantityBoxes is what is expected on the rack: book − GIT-IN + GIT-OUT. Optional: older servers do not send these. */
  bookQuantityBoxes?: number | null;
  gitInBoxes?: number;
  gitOutBoxes?: number;
  gitInReferences?: string[] | null;
  gitOutReferences?: string[] | null;
  hasTransit?: boolean;
  /** Boxes waiting to be picked that the count did not find: the open pick is reduced by them at close. */
  pickShortfallBoxes?: number;
  /** Set on the card returned after a correction or found stock that breaks the material's storage rule or overfills a floor location.
   * The count is still recorded; this is a warning only. */
  storageWarning?: string | null;
}

export interface CycleCountCardsDto {
  batchId: number;
  batchNumber: string;
  rackCode: string;
  batchStatus: number;
  rackStatus: number;
  cards: CycleCountCardDto[];
  includesDamageStock: boolean;
  totalCards: number;
  completedCards: number;
  pendingCards: number;
  completionPercent: number;
}

export interface CycleCountSubmitSummaryDto {
  batchId: number;
  batchNumber: string;
  warehouseName: string;
  rackCode: string;
  totalCards: number;
  verifiedCards: number;
  correctedCards: number;
  pendingCards: number;
  excludedCards: number;
  totalDifferenceBoxes: number;
  totalAbsoluteDifferenceBoxes: number;
  canSubmit: boolean;
  blocker: string | null;
  uncountedDamageCards: number;
  toSubmitCards: number;
  submittedCards: number;
  isPartial: boolean;
}

export interface CycleCountSubmitResultDto {
  batchNumber: string;
  rackCode: string;
  alreadySubmitted: boolean;
  verifiedCards: number;
  correctedCards: number;
  stockChanges: number;
  isPartial: boolean;
  remainingCards: number;
}

export interface CycleCountFreezeDto {
  isFrozen: boolean;
  batchNumber: string | null;
  message: string | null;
}

// ----- Consolidated Pick-list (information only) -----

export interface ConsolidatedPickGroupDto {
  aopDescriptionId?: number | null;
  aopCode: string;
  /** Planned boxes; doneBoxes of them have their pick submitted. */
  totalBoxes: number;
  doneBoxes: number;
  percentDone: number;
  locationCount: number;
  vehicleCount: number;
}

/** One rack code with what is still to be picked in it. */
export interface ConsolidatedRackGroupDto {
  rackCode: string;
  totalBoxes: number;
  doneBoxes: number;
  percentDone: number;
  locationCount: number;
  vehicleCount: number;
  /** First and last location of the whole rack, e.g. "A-01-01" to "A-10-05". */
  fromLocation?: string | null;
  toLocation?: string | null;
}

export interface ConsolidatedRackListDto {
  racks: ConsolidatedRackGroupDto[];
  totalBoxes: number;
  doneBoxes: number;
  percentDone: number;
  orderCount: number;
  hasMapping: boolean;
  mineOnly: boolean;
  myBrandCodes: string[];
}

export interface ConsolidatedPickListDto {
  groups: ConsolidatedPickGroupDto[];
  totalBoxes: number;
  doneBoxes: number;
  percentDone: number;
  orderCount: number;
  /** Brands are mapped to the signed-in user, so "My List" exists for them. */
  hasMapping: boolean;
  /** The list is limited to the user's brands. */
  mineOnly: boolean;
  myBrandCodes: string[];
}

export interface ConsolidatedPickVehicleDto {
  name: string;
  /** "Vehicle", or "Destination" / "Reference" when the vehicle field was left empty. */
  kind: "Vehicle" | "Destination" | "Reference";
  boxes: number;
  doneBoxes: number;
  references: { referenceNumber: string; boxes: number; doneBoxes: number }[];
  /** Where a vehicle's boxes go; empty for the other kinds, whose name already says it. */
  destinations: string[];
}

export interface ConsolidatedPickCardDto {
  key: string;
  materialNumber: number;
  materialDescription: string;
  mfgMonthLabel: string;
  locationCode: string;
  isVirtual: boolean;
  warehouseCode?: string | null;
  boxes: number;
  doneBoxes: number;
  onVehicleBoxes: number;
  vehicles: ConsolidatedPickVehicleDto[];
}

export interface ConsolidatedPickCardsDto {
  aopCode: string;
  totalBoxes: number;
  doneBoxes: number;
  percentDone: number;
  cards: ConsolidatedPickCardDto[];
}

export type ProductivityDirection = "Inward" | "Outward";
export type ProductivityOrderFilter = "All" | "Late" | "Open" | "Completed";

/** Minutes, round the clock and inside the working shift. */
export interface DurationDto {
  elapsedMinutes: number;
  workingMinutes: number;
}

export interface ProductivityAnalysisDto {
  /** Dates are "yyyy-MM-dd". */
  from: string;
  to: string;
  settings: { shiftStartMinutes: number; shiftEndMinutes: number; timeZoneId: string };
  targetMinutes: number;
  kpis: {
    uploaded: number;
    completed: number;
    open: number;
    rejected: number;
    notRequired: number;
    boxes: number;
    completedBoxes: number;
    timed: number;
    average: DurationDto | null;
    median: DurationDto | null;
    percentile90: DurationDto | null;
    withinTarget: number;
    withinTargetPercent: number | null;
  };
  stages: { name: string; totalElapsedMinutes: number; totalWorkingMinutes: number; average: DurationDto | null }[];
  aging: { bucket: string; orders: number; boxes: number }[];
  pickers: {
    userName: string;
    fullName: string;
    orders: number;
    items: number;
    boxes: number;
    activeDays: number;
    boxesPerActiveDay: number;
    averageResponse: DurationDto | null;
    typicalGapMinutes: number | null;
    shortPicks: number;
    skippedPicks: number;
    sharePercent: number;
    withinTargetPercent: number | null;
  }[];
  completers: {
    userName: string;
    fullName: string;
    role: string;
    orders: number;
    boxes: number;
    averageTat: DurationDto | null;
    withinTargetPercent: number | null;
    averageWait: DurationDto | null;
    rejections: number;
  }[];
  uploaders: { userName: string; fullName: string; uploaded: number; rejected: number; rejectedPercent: number }[];
  users: { userName: string; fullName: string }[];
  warehouses: { id: number; code: string }[];
}

export interface ProductivityOrderDto {
  id: number;
  referenceNumber: string;
  status: string;
  boxes: number;
  items: number;
  submittedItems: number;
  uploadedBy: string;
  pickers: string[];
  completedBy: string | null;
  tat: DurationDto | null;
  withinTarget: boolean | null;
  uploadedLocal: string;
  completedLocal: string | null;
}

export interface ProductivityOrdersDto {
  items: ProductivityOrderDto[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
}

export interface ProductivityBreakdownDto {
  totalBoxes: number;
  slices: {
    name: string;
    boxes: number;
    percent: number;
    orders: number;
    pendingBoxes: number;
    topMaterials: { materialNumber: number; description: string; boxes: number }[];
  }[];
}

export interface ProductivityMaterialsDto {
  destinations: ProductivityBreakdownDto;
  aopInward: ProductivityBreakdownDto;
  aopOutward: ProductivityBreakdownDto;
  unsavedInwardBoxes: number;
}

// --- Admin / head supervisor: dashboard and reports ---

/** Boxes of one material in one age group, with the codes the dashboard filters on. */
export interface StockAgingRowDto {
  materialNumber: number;
  materialDescription: string;
  brandCode: string;
  aopCode: string;
  ageBucket: string;
  boxes: number;
}

export interface SeasonBreakdownDto {
  seasonId: number;
  seasonCode: string;
  seasonName: string;
  totalQuantityBoxes: number;
  materialCount: number;
}

/** GET /api/dashboard/summary - the web Warehouse Dashboard's stock summary. */
export interface StockSummaryDto {
  totalRacks: number;
  totalPalletPositions: number;
  occupiedPalletPositions: number;
  occupancyPercent: number;
  totalCapacityBoxes: number;
  freeCapacityBoxes: number;
  fullLocationCount: number;
  lowStockLocationCount: number;
  emptyLocationCount: number;
  totalStockBoxes: number;
  totalActiveMaterials: number;
  pendingPutawayTransactions: number;
  pendingPulloutTransactions: number;
  pendingPutawayBoxes: number;
  reservedLocationCount: number;
  exceptionLineCount: number;
  todayInwardTransactions: number;
  todayInwardBoxes: number;
  todayConfirmedBoxes: number;
  todayPulloutTransactions: number;
  todayPickedBoxes: number;
  todayPulloutBoxes: number;
  virtualLocationsInUse: number;
  virtualStockBoxes: number;
  /** GRNs with a location the picker still has to put away (older servers do not send it). */
  putawayQueueTransactions?: number;
  /** Pullouts whose Loading Completed was pressed today, and their boxes. */
  todayLoadingCompletedTransactions?: number;
  todayLoadingCompletedBoxes?: number;
  bySeason: SeasonBreakdownDto[];
}

/** Answer from the role-aware AI assistant. `declined` means nothing in the user's role could answer
 * (the text is in `summary`); otherwise `columns`/`rows` hold the table behind the summary. */
export interface AssistantAnswerDto {
  target: string;
  reasoning: string;
  summary: string;
  columns: string[];
  rows: Record<string, string>[];
  totalCount: number;
  declined: boolean;
}

/** Something rich the chat produced next to its text. `type` is table | bar | pie | download. */
export interface ChatAttachmentDto {
  type: "table" | "bar" | "pie" | "download" | "confirm";
  title: string;
  columns?: string[] | null;
  rows?: string[][] | null;
  totalCount: number;
  points?: { label: string; value: number }[] | null;
  downloadId?: string | null;
  fileName?: string | null;
  actionId?: string | null;
  canConfirm?: boolean;
}

export interface ChatReplyDto {
  text: string;
  attachments: ChatAttachmentDto[];
  /** Up to three follow-up questions to offer as one-tap chips. */
  suggestions?: string[] | null;
}

export interface ChatImageDto {
  mediaType: string;
  /** Plain base64, no "data:" prefix. */
  data: string;
}

export interface ChatMessageDto {
  role: "user" | "assistant";
  text: string;
  images?: ChatImageDto[];
}

export interface AiImportResultDto {
  title: string;
  lines: string[];
  problems: number;
}

// --- Pending Inward / Pending Pull-out (uploaded, not initiated) ---

export const InwardPriority = { Normal: 0, Possible: 1, Priority: 2 } as const;
// eslint-disable-next-line @typescript-eslint/no-redeclare
export type InwardPriority = (typeof InwardPriority)[keyof typeof InwardPriority];

/** An inward truck a pull-out waits for: a pending GRN, or a started one still being put away (GIT-IN). */
export interface LinkedInwardDto {
  id: number;
  referenceNumber: string;
  vehicleNumber?: string | null;
  lrNumber?: string | null;
  isPending: boolean;
}

/** A pull-out waiting for a material an inward truck brings. */
export interface LinkedPulloutDto {
  id: number;
  referenceNumber: string;
  vehicleNumber?: string | null;
  destination?: string | null;
  isPending: boolean;
  shortBoxes: number;
}

export interface InwardLinkLineDto {
  materialNumber: number;
  materialDescription: string;
  pullouts: LinkedPulloutDto[];
}

export interface PulloutLinkLineDto {
  materialNumber: number;
  materialDescription: string;
  shortBoxes: number;
  inwards: LinkedInwardDto[];
}

export interface PendingInwardLineDto {
  materialNumber: number;
  materialDescription: string;
  mfgMonthLabel: string;
  quantityBoxes: number;
  isShortForPullout: boolean;
}

export interface PendingInwardDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  warehouseId: number;
  warehouseName: string;
  vehicleNumber?: string | null;
  lrNumber?: string | null;
  receivedFrom?: string | null;
  isPkmless: boolean;
  lineCount: number;
  totalBoxes: number;
  priority: InwardPriority;
  priorityMaterials: string[];
  neededByPullouts: string[];
  lines: PendingInwardLineDto[];
  neededBy: LinkedPulloutDto[];
}

export interface PendingPulloutLineDto {
  materialNumber: number;
  materialDescription: string;
  plantName?: string | null;
  requestedBoxes: number;
  shortBoxes: number;
  waitingForTrucks: string[];
  trucks: LinkedInwardDto[];
}

export interface PendingPulloutDto {
  id: number;
  referenceNumber: string;
  createdAt: string;
  warehouseId: number;
  warehouseName: string;
  vehicleNumber?: string | null;
  destinations: string[];
  clientIndentNumber?: string | null;
  lineCount: number;
  totalBoxes: number;
  shortBoxes: number;
  lines: PendingPulloutLineDto[];
}

export interface PickerPendingCountsDto {
  putawayGrns: number;
  pkmGrns: number;
  pulloutPicklists: number;
  pendingInward: number;
  pendingPullouts: number;
}

export interface RefreshPulloutPicksResult {
  referenceNumber: string;
  droppedBoxes: number;
  allocatedBoxes: number;
  stillShortBoxes: number;
  rechosenBoxes?: number;
}
