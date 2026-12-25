import { apiDownload, apiRequest, apiUpload } from "./client";
import type {
  InwardLinkLineDto,
  PulloutLinkLineDto,
  StockAgingRowDto,
  AssistantAnswerDto,
  AiImportResultDto,
  ChatMessageDto,
  ChatReplyDto,
  StockSummaryDto,
  AopLocationOptionDto,
  AssignInwardPutawayPkmRequest,
  ChangeInwardPutawayLocationRequest,
  ChangePulloutPickLocationRequest,
  ConfirmPickRequest,
  ConfirmPickResult,
  ConsolidatedPickCardsDto,
  ConsolidatedPickListDto,
  ConsolidatedRackListDto,
  ProductivityAnalysisDto,
  ProductivityDirection,
  ProductivityMaterialsDto,
  ProductivityOrderFilter,
  ProductivityOrdersDto,
  CycleCountBatchDto,
  CycleCountCardDto,
  CycleCountCardsDto,
  CycleCountFreezeDto,
  CycleCountLocationDto,
  CycleCountSubmitResultDto,
  CycleCountSubmitSummaryDto,
  InwardDetailDto,
  InwardHistoryDto,
  InwardPalletChangeOptionDto,
  InwardResultDto,
  InwardSheetImportOutcome,
  InwardVarianceDto,
  InwardVarianceTypeValue,
  LoginResponse,
  MaterialDto,
  PaginatedList,
  PalletPositionDto,
  PickRemainderDto,
  PickerPulloutDto,
  PulloutAddOptionDto,
  AddPulloutPickResult,
  PickerPlaceInwardPutawayRequest,
  PickerPlaceInwardPutawayResult,
  PulloutDetailDto,
  PulloutHistoryDto,
  PulloutPickChangeOptionDto,
  PulloutResultDto,
  RecordExcessMaterialResult,
  RelocationSuggestionDto,
  SubmitInwardWithoutPkmRequest,
  WarehouseOption,
  PendingInwardDto,
  PendingPulloutDto,
  PickerPendingCountsDto,
  RefreshPulloutPicksResult,
} from "../types/api";

export function login(email: string, password: string, coords?: { latitude: number; longitude: number }): Promise<LoginResponse> {
  return apiRequest<LoginResponse>("/api/auth/login", {
    method: "POST",
    body: { email, password, latitude: coords?.latitude, longitude: coords?.longitude },
  });
}

export function getWarehouses(token: string): Promise<WarehouseOption[]> {
  return apiRequest<WarehouseOption[]>("/api/warehouses", { token });
}

export function searchMaterials(token: string, search: string, pageNumber = 1, pageSize = 15): Promise<PaginatedList<MaterialDto>> {
  return apiRequest<PaginatedList<MaterialDto>>("/api/materials", {
    token,
    query: { search, pageNumber, pageSize },
  });
}

export function submitInwardWithoutPkm(token: string, request: SubmitInwardWithoutPkmRequest): Promise<InwardResultDto> {
  return apiRequest<InwardResultDto>("/api/inward-no-pkm/submit", { token, method: "POST", body: request });
}

export function importInwardWorkbook(token: string, fileUri: string, fileName: string, warehouseId: number): Promise<InwardSheetImportOutcome[]> {
  const form = new FormData();
  // React Native's FormData accepts this { uri, name, type } shape for file fields - standard
  // Expo pattern for uploading a document-picker result.
  form.append("file", {
    uri: fileUri,
    name: fileName,
    type: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  } as unknown as Blob);
  form.append("warehouseId", String(warehouseId));
  return apiUpload<InwardSheetImportOutcome[]>("/api/inward-no-pkm/import", form, token);
}

export function getSampleTemplate(token: string) {
  return apiDownload("/api/inward-no-pkm/sample-template", token);
}

export function getInwardHistory(
  token: string,
  options: { search?: string; warehouseId?: number; pageNumber?: number; pageSize?: number } = {},
): Promise<PaginatedList<InwardHistoryDto>> {
  return apiRequest<PaginatedList<InwardHistoryDto>>("/api/inward-no-pkm/history", {
    token,
    query: {
      search: options.search,
      warehouseId: options.warehouseId,
      pageNumber: options.pageNumber ?? 1,
      pageSize: options.pageSize ?? 20,
    },
  });
}

export function getInwardDetail(token: string, id: number): Promise<InwardDetailDto> {
  return apiRequest<InwardDetailDto>(`/api/inward-no-pkm/${id}`, { token });
}

export function downloadInwardDetail(token: string, id: number) {
  return apiDownload(`/api/inward-no-pkm/${id}/download`, token);
}

export function assignInwardPutawayPkm(token: string, request: AssignInwardPutawayPkmRequest): Promise<InwardResultDto> {
  return apiRequest<InwardResultDto>("/api/inward-no-pkm/assign-pkm", { token, method: "POST", body: request });
}

export function getPalletPosition(token: string, locationCode: string): Promise<PalletPositionDto> {
  return apiRequest<PalletPositionDto>(`/api/racks/pallet-position/${encodeURIComponent(locationCode)}`, { token });
}

// --- Floor Supervisor: Inward putaway edit/confirm ---

export function getInwardPutawayLocationOptions(token: string, putawayId: number): Promise<InwardPalletChangeOptionDto[]> {
  return apiRequest<InwardPalletChangeOptionDto[]>(`/api/inward-no-pkm/putaways/${putawayId}/location-options`, { token });
}

export function changeInwardPutawayLocation(token: string, putawayId: number, request: ChangeInwardPutawayLocationRequest): Promise<InwardResultDto> {
  return apiRequest<InwardResultDto>(`/api/inward-no-pkm/putaways/${putawayId}/change-location`, { token, method: "POST", body: request });
}

export function confirmInwardPutaway(token: string, referenceNumber: string): Promise<InwardResultDto> {
  return apiRequest<InwardResultDto>(`/api/inward-no-pkm/${encodeURIComponent(referenceNumber)}/confirm`, { token, method: "POST" });
}

// --- Floor Supervisor: Pullout (outward) queue, edit pick location, confirm ---

export function getPulloutQueue(
  token: string,
  options: { search?: string; warehouseId?: number; pageNumber?: number; pageSize?: number } = {},
): Promise<PaginatedList<PulloutHistoryDto>> {
  return apiRequest<PaginatedList<PulloutHistoryDto>>("/api/pullout/queue", {
    token,
    query: {
      search: options.search,
      warehouseId: options.warehouseId,
      pageNumber: options.pageNumber ?? 1,
      pageSize: options.pageSize ?? 20,
    },
  });
}

export function getPulloutDetail(token: string, id: number): Promise<PulloutDetailDto> {
  return apiRequest<PulloutDetailDto>(`/api/pullout/${id}`, { token });
}

export function getPulloutPickOptions(
  token: string,
  params: { referenceNumber: string; materialNumber: number; currentLocationCode: string; mfgMonthLabel: string },
): Promise<PulloutPickChangeOptionDto[]> {
  return apiRequest<PulloutPickChangeOptionDto[]>("/api/pullout/picker/pick-options", { token, query: params });
}

export function changePulloutPickLocation(token: string, request: ChangePulloutPickLocationRequest): Promise<PulloutResultDto> {
  return apiRequest<PulloutResultDto>("/api/pullout/picker/change-pick-location", { token, method: "POST", body: request });
}

/** Posted pullouts and legacy allocated drafts with a pick the picker has not confirmed. */
export function getPickerPulloutQueue(
  token: string,
  options: { search?: string; pageNumber?: number; pageSize?: number } = {},
): Promise<PaginatedList<PickerPulloutDto>> {
  return apiRequest<PaginatedList<PickerPulloutDto>>("/api/pullout/picker/queue", {
    token,
    query: { search: options.search, pageNumber: options.pageNumber ?? 1, pageSize: options.pageSize ?? 20 },
  });
}

/** Everything still to be picked across all pullouts, by AOP code (read only). */
export function getConsolidatedPickList(token: string, mine?: boolean): Promise<ConsolidatedPickListDto> {
  return apiRequest<ConsolidatedPickListDto>("/api/pullout/consolidated", { token, query: { mine } });
}

/** The same open picks grouped by rack, so a forklift driver can walk the racks in order. */
export function getConsolidatedRackList(token: string, mine?: boolean): Promise<ConsolidatedRackListDto> {
  return apiRequest<ConsolidatedRackListDto>("/api/pullout/consolidated/racks", { token, query: { mine } });
}

/** The material / location cards of one AOP code (the id is left out for materials without one), or - with a rack code - the open locations of that rack in walking order. */
export function getConsolidatedPickCards(token: string, aopDescriptionId?: number, mine?: boolean, rackCode?: string): Promise<ConsolidatedPickCardsDto> {
  return apiRequest<ConsolidatedPickCardsDto>("/api/pullout/consolidated/cards", { token, query: { aopDescriptionId, mine, rackCode } });
}

/** The picker's final Confirm of a pick-list once every pick is confirmed: sets the pick reference to confirmed. */
export function confirmPulloutPicklist(token: string, pulloutId: number): Promise<{ referenceNumber: string; pickCount: number; pickedBoxes: number }> {
  return apiRequest<{ referenceNumber: string; pickCount: number; pickedBoxes: number }>(`/api/pullout/${pulloutId}/confirm-picklist`, { token, method: "POST" });
}

/** The boxes left at a pick's location now, so "move the remaining X" can be offered before the pick is confirmed. */
export function getPickRemainder(token: string, pickId: number): Promise<PickRemainderDto> {
  return apiRequest<PickRemainderDto>(`/api/pullout/picks/${pickId}/remainder`, { token });
}

export function getRelocationSuggestions(token: string, pickId: number, quantity: number): Promise<RelocationSuggestionDto[]> {
  return apiRequest<RelocationSuggestionDto[]>(`/api/pullout/picks/${pickId}/relocation-suggestions`, { token, query: { quantity } });
}

/** Confirms one persisted pick; with moveRemaining the boxes left at that location move in the same transaction. */
export function confirmPulloutPick(token: string, pickId: number, request: ConfirmPickRequest): Promise<ConfirmPickResult> {
  return apiRequest<ConfirmPickResult>(`/api/pullout/picks/${pickId}/confirm`, { token, method: "POST", body: request });
}

export function confirmPullout(token: string, referenceNumber: string): Promise<PulloutResultDto> {
  return apiRequest<PulloutResultDto>(`/api/pullout/${encodeURIComponent(referenceNumber)}/confirm`, { token, method: "POST" });
}

// --- Picker Put-away: confirm/change qty, PKM and location for pending GRN locations ---

export function getPickerPutawayQueue(
  token: string,
  options: { search?: string; pageNumber?: number; pageSize?: number; brands?: string[] } = {},
): Promise<PaginatedList<InwardHistoryDto> & { totalBoxes?: number }> {
  return apiRequest<PaginatedList<InwardHistoryDto> & { totalBoxes?: number }>("/api/picker-putaway/queue", {
    token,
    query: {
      search: options.search,
      brands: options.brands && options.brands.length > 0 ? options.brands.join(",") : undefined,
      pageNumber: options.pageNumber ?? 1,
      pageSize: options.pageSize ?? 10,
    },
  });
}

export function getPickerPutawayBrands(token: string): Promise<string[]> {
  return apiRequest<string[]>("/api/picker-putaway/brands", { token });
}

export function getPickerLocationOptions(token: string): Promise<AopLocationOptionDto[]> {
  return apiRequest<AopLocationOptionDto[]>("/api/picker-putaway/location-options", { token });
}

/** The picker's final Confirm of a GRN posted on upload; locks its locations against further picker changes. */
export function confirmPickerPutaway(token: string, transactionId: number): Promise<{ referenceNumber: string; locationCount: number }> {
  return apiRequest<{ referenceNumber: string; locationCount: number }>(`/api/picker-putaway/${transactionId}/confirm`, { token, method: "POST" });
}

export function placePickerPutaway(
  token: string,
  putawayId: number,
  request: PickerPlaceInwardPutawayRequest,
): Promise<PickerPlaceInwardPutawayResult> {
  return apiRequest<PickerPlaceInwardPutawayResult>(`/api/picker-putaway/putaways/${putawayId}/place`, {
    token,
    method: "POST",
    body: request,
  });
}

// ---- Supervisor review (Inward.Confirm)

/** Boxes of a put-away that are damaged / short / do not match the inbound. The put-away row shrinks by that many boxes. */
export function recordInwardVariance(
  token: string,
  putawayId: number,
  request: {
    type: InwardVarianceTypeValue;
    quantityBoxes: number;
    remarks: string;
    actualMaterialId?: number;
    actualMfgMonthText?: string;
    destinationPalletPositionId?: number;
  },
): Promise<InwardVarianceDto> {
  return apiRequest<InwardVarianceDto>(`/api/supervisor/putaway/putaways/${putawayId}/variances`, { token, method: "POST", body: request });
}

export function removeInwardVariance(token: string, varianceId: number): Promise<void> {
  return apiRequest<void>(`/api/supervisor/putaway/variances/${varianceId}/remove`, { token, method: "POST" });
}

/** Extra material found while unloading: posted to stock at the chosen location straight away. */
export function recordExcessMaterial(
  token: string,
  transactionId: number,
  request: {
    materialId: number;
    mfgMonthText: string;
    palletPositionId: number;
    quantityBoxes: number;
    remarks: string;
    acknowledgeWarning?: boolean;
  },
): Promise<RecordExcessMaterialResult> {
  return apiRequest<RecordExcessMaterialResult>(`/api/supervisor/putaway/${transactionId}/excess`, { token, method: "POST", body: request });
}

export function searchSupervisorMaterials(token: string, search: string, pageNumber = 1, pageSize = 15): Promise<PaginatedList<MaterialDto>> {
  const query = `search=${encodeURIComponent(search)}&pageNumber=${pageNumber}&pageSize=${pageSize}`;
  return apiRequest<PaginatedList<MaterialDto>>(`/api/supervisor/materials?${query}`, { token });
}

// ---- Supervisor: add material to an open pick-list (Pullout.Edit)

export function getPulloutAddOptions(token: string, pulloutId: number, materialId: number): Promise<PulloutAddOptionDto[]> {
  return apiRequest<PulloutAddOptionDto[]>(`/api/pullout/${pulloutId}/add-options?materialId=${materialId}`, { token });
}

export function addPulloutPick(
  token: string,
  pulloutId: number,
  request: { materialId: number; palletPositionId: number; quantityBoxes: number; overrideReason?: string | null },
): Promise<AddPulloutPickResult> {
  return apiRequest<AddPulloutPickResult>(`/api/pullout/${pulloutId}/add-pick`, { token, method: "POST", body: request });
}


// ---- Cycle Count (CycleCount.Perform / CycleCount.Submit)

const cc = "/api/cycle-count";
const rackPath = (batchId: number, rackCode: string) => `${cc}/batches/${batchId}/racks/${encodeURIComponent(rackCode)}`;

export function getMyCycleCountBatches(token: string): Promise<CycleCountBatchDto[]> {
  return apiRequest<CycleCountBatchDto[]>(`${cc}/my-batches`, { token });
}

export function startCycleCount(token: string, batchId: number): Promise<CycleCountBatchDto> {
  return apiRequest<CycleCountBatchDto>(`${cc}/batches/${batchId}/start`, { token, method: "POST" });
}

export function getCycleCountLocations(token: string, batchId: number, rackCode: string): Promise<CycleCountLocationDto[]> {
  return apiRequest<CycleCountLocationDto[]>(`${rackPath(batchId, rackCode)}/locations`, { token });
}

export function getCycleCountCards(token: string, batchId: number, rackCode: string, from?: string, to?: string, stockSubtypeId?: number): Promise<CycleCountCardsDto> {
  return apiRequest<CycleCountCardsDto>(`${rackPath(batchId, rackCode)}/cards`, { token, query: { from, to, stockSubtypeId } });
}

export function getCycleCountSummary(token: string, batchId: number, rackCode: string): Promise<CycleCountSubmitSummaryDto> {
  return apiRequest<CycleCountSubmitSummaryDto>(`${rackPath(batchId, rackCode)}/summary`, { token });
}

export function submitCycleCountRack(token: string, batchId: number, rackCode: string): Promise<CycleCountSubmitResultDto> {
  return apiRequest<CycleCountSubmitResultDto>(`${rackPath(batchId, rackCode)}/submit`, { token, method: "POST" });
}

export function verifyCycleCountCard(token: string, cardId: number): Promise<CycleCountCardDto> {
  return apiRequest<CycleCountCardDto>(`${cc}/cards/${cardId}/verify`, { token, method: "POST" });
}

export function correctCycleCountCard(
  token: string,
  cardId: number,
  request: { materialNumber: number | null; mfgMonthText: string | null; physicalQuantityBoxes: number; stockSubtypeId?: number },
): Promise<CycleCountCardDto> {
  return apiRequest<CycleCountCardDto>(`${cc}/cards/${cardId}/correct`, { token, method: "POST", body: request });
}

export function addCycleCountFoundStock(
  token: string,
  batchId: number,
  request: { palletPositionId: number; materialNumber: number; mfgMonthText: string; physicalQuantityBoxes: number; stockSubtypeId?: number },
): Promise<CycleCountCardDto> {
  return apiRequest<CycleCountCardDto>(`${cc}/batches/${batchId}/found-stock`, { token, method: "POST", body: request });
}

export function searchCycleCountMaterials(token: string, search: string, pageNumber = 1, pageSize = 15): Promise<PaginatedList<MaterialDto>> {
  const query = `search=${encodeURIComponent(search)}&pageNumber=${pageNumber}&pageSize=${pageSize}`;
  return apiRequest<PaginatedList<MaterialDto>>(`${cc}/materials?${query}`, { token });
}

export function getCycleCountFreeze(token: string, warehouseId: number): Promise<CycleCountFreezeDto> {
  return apiRequest<CycleCountFreezeDto>(`${cc}/freeze`, { token, query: { warehouseId } });
}

export function enableCycleCountDamage(token: string, batchId: number, rackCode: string): Promise<number> {
  return apiRequest<number>(`${rackPath(batchId, rackCode)}/damage`, { token, method: "POST" });
}

export interface ProductivityFilter {
  /** "yyyy-MM-dd"; both left out for the last 30 days. */
  from?: string;
  to?: string;
  warehouseId?: number;
}

export function getProductivityAnalysis(token: string, direction: ProductivityDirection, filter: ProductivityFilter, user?: string): Promise<ProductivityAnalysisDto> {
  return apiRequest<ProductivityAnalysisDto>("/api/productivity/analysis", { token, query: { direction, ...filter, user } });
}

export function getProductivityOrders(
  token: string, direction: ProductivityDirection, filter: ProductivityFilter, user: string | undefined, orders: ProductivityOrderFilter, pageNumber: number,
): Promise<ProductivityOrdersDto> {
  return apiRequest<ProductivityOrdersDto>("/api/productivity/orders", { token, query: { direction, ...filter, user, filter: orders, pageNumber } });
}

export function getProductivityMaterials(token: string, filter: ProductivityFilter): Promise<ProductivityMaterialsDto> {
  return apiRequest<ProductivityMaterialsDto>("/api/productivity/materials", { token, query: { ...filter } });
}

// --- Admin / head supervisor: dashboard and reports (read-only) ---

export function getDashboardStockAging(token: string): Promise<StockAgingRowDto[]> {
  return apiRequest<StockAgingRowDto[]>("/api/dashboard/stock-aging", { token });
}

export function getDashboardSummary(token: string): Promise<StockSummaryDto> {
  return apiRequest<StockSummaryDto>("/api/dashboard/summary", { token });
}

export function getReportWarehouses(token: string): Promise<WarehouseOption[]> {
  return apiRequest<WarehouseOption[]>("/api/reports/warehouses", { token });
}

export type ReportQuery = Record<string, string | number | boolean | undefined>;

/** One typed-loosely entry point for every report: the screen's report definition (reports/definitions.ts) knows the path
 * and how to read the response, so each report does not need its own wrapper. */
export function getReport<T>(token: string, path: string, query: ReportQuery): Promise<T> {
  return apiRequest<T>(`/api/reports/${path}`, { token, query });
}

/** The same report as an Excel file (needs the Reports.Export permission on the server). */
export function downloadReport(token: string, path: string, query: ReportQuery) {
  return apiDownload(`/api/reports/${path}`, token, { ...query, export: true });
}

// --- AI assistant (every role; the server limits what it can reach to the caller's permissions) ---

export function askAssistant(token: string, question: string): Promise<AssistantAnswerDto> {
  return apiRequest<AssistantAnswerDto>("/api/assistant/ask", { method: "POST", token, body: { question } });
}

/** The outside AI company chat data goes to, or null when the AI runs on our own server. */
export function getAssistantProvider(token: string): Promise<{ company: string | null }> {
  return apiRequest<{ company: string | null }>("/api/assistant/provider", { token });
}

export function chatWithAssistant(token: string, messages: ChatMessageDto[]): Promise<ChatReplyDto> {
  return apiRequest<ChatReplyDto>("/api/assistant/chat", { method: "POST", token, body: { messages } });
}

/** The user's own tap on Confirm: only this saves a change Nexa prepared. */
export function confirmAssistantAction(token: string, id: string): Promise<AiImportResultDto> {
  return apiRequest<AiImportResultDto>(`/api/assistant/actions/${id}/confirm`, { method: "POST", token });
}

export function cancelAssistantAction(token: string, id: string): Promise<void> {
  return apiRequest<void>(`/api/assistant/actions/${id}/cancel`, { method: "POST", token });
}

export function downloadAssistantFile(token: string, id: string) {
  return apiDownload(`/api/assistant/download/${id}`, token);
}

// --- Pending Inward / Pending Pull-out: uploaded orders waiting for Initiate Unloading / Initiate Loading ---

export function getPendingInward(token: string, search?: string): Promise<PendingInwardDto[]> {
  return apiRequest<PendingInwardDto[]>("/api/inward/pending", { token, query: { search } });
}

/** Initiate Unloading: put-away locations are given and the boxes are added to stock (GIT-IN until put away). */
export function initiateInward(token: string, id: number): Promise<InwardResultDto> {
  return apiRequest<InwardResultDto>(`/api/inward/${id}/initiate`, { token, method: "POST" });
}

/** The pull-outs waiting for this GRN's materials (while it is pending or still being put away). */
export function getInwardLinks(token: string, inwardId: number): Promise<InwardLinkLineDto[]> {
  return apiRequest<InwardLinkLineDto[]>(`/api/inward/${inwardId}/links`, { token });
}

/** The inward trucks (GRN, vehicle, LR) this pull-out waits for, per material stock cannot cover. */
export function getPulloutLinks(token: string, pulloutId: number): Promise<PulloutLinkLineDto[]> {
  return apiRequest<PulloutLinkLineDto[]>(`/api/pullout/${pulloutId}/links`, { token });
}

export function getPendingPullouts(token: string, search?: string): Promise<PendingPulloutDto[]> {
  return apiRequest<PendingPulloutDto[]>("/api/pullout/pending", { token, query: { search } });
}

/** Initiate Loading: picks are given (oldest PKM first) and the boxes are taken from stock (GIT-OUT until picked). */
export function initiatePullout(token: string, id: number): Promise<PulloutResultDto> {
  return apiRequest<PulloutResultDto>(`/api/pullout/${id}/initiate`, { token, method: "POST" });
}

/** Badge counts for the Picker Workspace: pending orders and open work. */
export function getPickerPendingCounts(token: string): Promise<PickerPendingCountsDto> {
  return apiRequest<PickerPendingCountsDto>("/api/picker/pending-counts", { token });
}

/** Refresh Pick: re-chooses the picks the picker has not submitted yet from the stock available now. */
export function refreshPulloutPick(token: string, referenceNumber: string): Promise<RefreshPulloutPicksResult> {
  return apiRequest<RefreshPulloutPicksResult>(`/api/pullout/${encodeURIComponent(referenceNumber)}/refresh-pick`, { token, method: "POST" });
}

/** Refresh Put-away: re-allocates the put-aways the picker has not acted on. */
export function refreshInwardPutaway(token: string, id: number): Promise<InwardResultDto> {
  return apiRequest<InwardResultDto>(`/api/inward/${id}/refresh-putaway`, { token, method: "POST" });
}
