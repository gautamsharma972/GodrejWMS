# Draft status and fix checklist: implementation plan

Branch `feature/floor-locations`. No commit until the whole Draft-status work is finished and Satish says so.
Web and mobile mirror each other in every step. The real database (GodrejWMS) is backed up to `WMS/db-backups`
before any migration runs. As Satish decided, it is built and tested on the dev database GodrejWMS itself (web 5129, API 5130),
backed up first to `db-backups/GodrejWMS-before-draft-status-20261224-171515.sql`, and the demo data is kept for the client demo.

## Order of work

| Step | What | Why this order |
|---|---|---|
| 0 | Back up the dev DB | Nothing touches a database before this |
| 1 | Status column, migration, central state rules | Everything else reads them |
| 2 | Upload stores a draft only; Initiate does today's upload work | Core of the change |
| 3 | Every state reader learns Draft | Stock counts stay right |
| 4 | Pending Inward / Pending Pull-out screens, permissions, priority trucks | User-facing part of Draft |
| 5 | Fix checklist (B1–B7) | Independent of Draft, built on the same base |
| 6 | Tests on MySQL, builds, test-copy walkthrough | Before reporting done |

## 1. Status column and central rules

**Domain.** New enum `OrderStatus { Draft = 0, Started = 1 }` on `InwardTransaction` and `PulloutTransaction`.
- Also `InitiatedAt` and `InitiatedByUserId` / `InitiatedByUserName`.
- Rejected, posted and completed stay derived from today's flags (`IsRejected`, `PostedAt`, `ConfirmedAt` …). The status only says whether stock work has started. This keeps every existing query correct for Started orders.

**Migration** `AddOrderStatus`:
- `AddColumn<int>("Status", defaultValue: 0)` on both tables, plus the Initiated columns.
- In the same `Up()`: `migrationBuilder.Sql("UPDATE InwardTransactions SET Status = 1")`, and the same for PulloutTransactions. Every existing order is Started the moment the column exists, so there is no deploy window. This goes **outside** the `INCLUDE_MIGRATION_SEED_DATA` guard, because it is schema-critical data, not seed data.
- Index `(Status, WarehouseId)` on both tables for the pending lists.
- The new permission rows go in `scripts/sql/draft-status-access.sql` (the same pattern as `cycle-count-access.sql`), because migration seeding is switched off in production.

**One place for the GIT-IN / GIT-OUT rules.**
- New `OrderStateRules` (Application/Common) with expression predicates: `IsDraft`, `IsStartedInward`, `IsPostedOpenPullout` (today's `IsConfirmed && UploadHash != null && ConfirmedAt == null`) and `IsGitInPutaway`.
- Every copy listed in step 3 is switched to these, so Draft is added once.

## 2. Upload makes a draft; Initiate does the stock work

**Upload** (`SubmitInward`, `SubmitInwardWithoutPkm`, `SubmitPullout`, and the workbook, Excel and paste imports that call them):
- Validate exactly as today: materials, quantities, PKM, duplicate checks, and the cycle-count freeze ("no uploads during a count").
- Give the reference number (YYYYMMDD + sequence) at upload. It never changes.
- Save the header and lines with `Status = Draft` and `IsConfirmed = false`, and the fingerprint for the 24-hour file check.
- No put-away rows, reservations, FIFO picks, PICK-RESERVED tags or stock postings.
- The duplicate checks treat a draft as an existing order. A rejected draft frees its vehicle, LR and file again.
- The fingerprint check moves from `UploadHash` to a new `UploadFingerprint` column. `UploadHash` keeps its current meaning ("posted on upload") and is set only at Initiate, so no "in transit" query needs changing for drafts to stay invisible.
- **Manual entries** (inward, inward no-PKM, manual pull-out) also become drafts, with no duplicate check, as decided.

**Initiate Unloading** (`InitiateInwardCommand`) and **Initiate Loading** (`InitiatePulloutCommand`):
- Permissions `Inward.InitiateUnloading` and `Pullout.InitiateLoading`.
- Run in `IUnitOfWork` (`InwardSubmissionLogic.RunOrderAsync` / SubmitPullout's transaction):
  1. Re-read the header with tracking. If it is not Draft: "This order has already been initiated." Change nothing.
  2. Cycle-count freeze check: blocked during a count.
  3. Run today's upload body on the stored lines: put-away engine with virtual overflow for inward; FIFO, GIT tagging and posting on upload for pull-out.
  4. Set `Status = Started`, `UploadHash`, `PostedAt` / `IsConfirmed` as today's upload does, `InitiatedAt` / `By`, and bump `RowVersion`.
  5. Save all of it in one transaction. Any failure rolls back everything and the order stays Draft.
- Two Initiates at once: the second fails on `RowVersion` (both headers carry it), retries, re-reads, sees Started and gets the "already initiated" message.
- Today's upload logic is moved into these commands, not copied, so upload-then-Initiate behaves exactly like today's upload.

**Reject a draft** (`RejectInward`, `RejectPullout`):
- "No stock to undo" is decided from the absence of put-aways or picks, not from the status alone.
- Only `IsRejected`, `RejectedAt` / `By` are set, and the fingerprint is cleared.

## 3. Every state reader learns Draft

All of these switch to `OrderStateRules`. Drafts have no child rows, so most are already safe. The filter is added explicitly anyway.

| Area | Files |
|---|---|
| Stock flow | `StockMaster/StockFlowStatus.cs`, `StockMaster/Queries/GetStockSummary.cs`, `Infrastructure/Services/VirtualLocationService.cs` |
| Cycle count | `CycleCount/CycleCountTransit.cs`, `CycleCount/Commands/ScheduleCommands.cs`, `CycleCount/CycleCountRules.cs` (drafts do not block creating a count; uploads are refused during a count; Initiate is refused during a count) |
| Conversion | `MaterialConversions/MaterialConversionRules.cs` (unchanged rule: In Stock only) |
| Inward | `PutawayPickReservation.cs`, `GetInwardDetail.cs`, `GetPickerPendingInward.cs`, `GetPickerPendingCounts.cs`, `InwardVarianceCommands.cs`, `ReallocateInward.cs`, `PickerPlaceInwardPutaway.cs`, `RefreshPostedInwardPutaway.cs`, `RefreshInwardPutaway.cs`, `ConfirmPickerPutaway.cs` |
| Pull-out | `GetPulloutDetail.cs`, `GetPickerPendingPullouts.cs`, `GetConsolidatedPickList.cs`, `GetPulloutHistory.cs` (supervisor's older queue), `RefreshPulloutPicks.cs`, `ConfirmPulloutPick.cs`, `ChangePulloutPickLocation.cs`, `AddPulloutPick.cs`, `ConfirmPulloutPicklist.cs` |
| Reports | `GetPendingConfirmationReport.cs`, `GetStockReconciliationReport.cs`, `Productivity/ProductivityData.cs`, `GetProductivityMaterials.cs`, dashboard counts |

- **Commands** that act on put-aways or picks refuse a draft with "Initiate this order first."
- **Pending counts** and the pending confirmation report: pending = draft + started + partly done.
- **Wording:** the word "Draft" is never shown. Labels are "Pending Inward" and "Pending Pull-out", and the draft column shows "Waiting to initiate".

## 4. Pending Inward / Pending Pull-out

**Permissions** (role and permission master, `PermissionKeys.All`):
- `Inward.ViewPending`, `Inward.InitiateUnloading`, `Pullout.ViewPending`, `Pullout.InitiateLoading`.
- Granted by default to Superadmin, Platform Admin, Head Supervisor, Supervisor and Floor Supervisor (in `draft-status-access.sql`). Pickers get them only if the admin ticks them.

**Queries:**
- `GetPendingInwardQuery`: drafts by warehouse, with reference, vehicle, LR, received from, lines, boxes, uploaded at / by.
  - **Priority:** a truck sorts to the top and is highlighted when one of its materials is short in stock for a pending pull-out.
  - "Short" means a draft or started pull-out line not covered by In Stock boxes.
  - A no-PKM line matches by material code alone and shows "possible priority".
- `GetPendingPulloutQuery`: drafts with vehicle, destination, lines and boxes.
  - **Truck-dependent preview:** which lines would wait for a pending inward truck. It counts boxes already held by started pull-outs, so the preview does not promise the same boxes twice.

**Web:**
- Transaction menu entries "Pending Inward" and "Pending Pull-out", each a list with an Initiate button per row and a confirm dialog.
- Count badges, priority highlight on the inward list.
- Hidden without the View permission; the Initiate button is hidden without the Initiate permission.

**Mobile:** the same two cards on the Picker Workspace and on the admin home, with the same count badges, list screens and Initiate action, gated the same way.

**PickersApi:**
- `GET /inward/pending`, `POST /inward/{id}/initiate`, `GET /pullout/pending`, `POST /pullout/{id}/initiate`.
- Each `RequireAuthorization` with the exact key. The command also carries `[RequiresPermission]`.

## 5. Fix checklist

**B1. Extra boxes picked**
- In `ConfirmPulloutPick`, an extra box is deducted from stock at submit, and the pick's planned quantity is set to the picked quantity. Loading Completed then finds a difference of 0 (`ConfirmPulloutPicklist.cs:117-124`).
- Lowering the quantity again returns the boxes in the same save.
- `RejectPullout`'s PICK-RESERVED cut counts only boxes never deducted from stock.

**B2. Reject after completion**
- Pull-out reject is hidden and refused once Loading Completed is done (`ConfirmedAt != null`).
- Inward reject is hidden and refused once Unloading Completed is done (the confirm in `ConfirmPickerPutaway`).
- No other new reject block.
- Web Detail pages and the mobile detail screens hide the button.

**B3. Retries**
- `InwardSubmissionLogic.RunOrderAsync` also retries a unique-key clash on `ReferenceNumber`, with a new reference each time.
- `SubmitPullout.cs:270` rethrows `DbUpdateConcurrencyException` instead of wrapping it, so the outer retry works.
- With references given at upload, the clash retry lives in the upload path. Initiate does not touch the reference.

**B4. SAP material upload** (`ImportSapMaterials.cs`)
- Validate the whole sheet first. On any error, list each one with its row number and create nothing.
- Error when two different 18-digit numbers share the last 8 digits.
- New materials default to Fast Moving. Rows marked DO NOT USE or BLOCKED are skipped and listed.

**B5. Refresh Pick / Refresh Put-away**
- New `Pullout.RefreshPick` and `Inward.RefreshPutaway`. `RefreshPulloutPicks`, `RefreshPostedInwardPutaway` and `RefreshInwardPutaway` require exactly that key, replacing today's any-of check.
- A small refresh-icon button on the web Detail pages and the mobile detail screens, shown only with the permission.
- Default grant: supervisor, floor supervisor, picker.
- PickersApi endpoints for both.
- Submitted rows stay untouched, as today.

**B6. Duplicate checks**
- "Today" means the Indian Standard Time day. A helper `IstClock.TodayRangeUtc(clock)` replaces `clock.UtcNow.Date` in `ImportInwardWorkbook(.WithoutPkm)` and `ImportPulloutWorkbook`.
- Add the same IST-date + vehicle + destination check to the single-sheet Excel and paste pull-out imports.
- Manual entries stay unchecked. The inward three-field check (LR + vehicle + received from) stays.

**B7. Remainder move after a partial-pallet pick**
- **At submit:** `ConfirmPulloutPick` posts the move straight away: `PickRelocate` ledger entries, source minus, destination plus. This is in the same save as the pick, with `MoveAppliedAt` set on the pick.
- **Warning first:** `RelocationRules` returns a *warning* (not an error) for over capacity, mixed material or PKM, a level or storage rule, or another material's location. Submit again with `AcknowledgeWarning` and a reason saves it, the same as `PickerPlaceInwardPutaway`.
- **Never refused:** a missing, inactive or other-warehouse location, the source cell itself, or a non-good-stock location.
- **Applied moves are final:**
  - Loading Completed skips them.
  - A re-submit of the pick, a change of pick location, Refresh Pick or reject never moves those boxes back.
  - A rollback returns only the picked boxes.
  - Once the move is applied, the pick's move fields can no longer be edited.
- **Web and mobile:** the warning, reason box and Submit again are added to `PulloutPicker/Index.razor` and `PulloutPickConfirmModal.tsx`.

## 6. Tests (MySQL, dev database)

New test files in `tests/GodrejWMS.Infrastructure.Tests`, plus a walkthrough on 5139/5140:

| Test | Checks |
|---|---|
| Migration on a copy with existing orders | Every existing order is Started; rejecting one right after the migration returns its stock |
| Upload → draft | No put-away, pick, reservation or stock change; reference fixed |
| Initiate = today's upload | Same put-aways and picks as the old path on the same data |
| Two Initiates at once | One succeeds, the other gets "already initiated"; stock counted once |
| Initiate during a freeze | Refused, nothing changed; upload during a count refused; drafts don't block creating a count |
| Reject a draft | No stock change, fingerprint cleared, same file uploads again |
| Extras + Loading Completed + reject | Stock deducted once at submit, 0 at Loading Completed, full return on reject (if before Loading Completed) |
| Remainder move applied, then re-submit / change location / refresh / reject / Loading Completed | The 2 boxes are moved exactly once and never back |
| Remainder move over capacity / mixed / other level | Warning first, saved with reason; refused cases still refused |
| Duplicate checks across IST midnight | 23:50 and 00:10 IST are different days; 00:10 and 05:00 IST are the same day |
| SAP import | Errors listed with row numbers, nothing created; 8-digit clash detected |
| Refresh permissions | Without the key the server refuses and the button is hidden |
| Full existing suite | Including the MySQL tests and the AI dry run |

Builds: web, PickersApi, and mobile `tsc` plus lint (no `expo prebuild`). An APK only if asked.

## Deployment notes

1. Back up production.
2. Deploy. The migration adds the column and marks every order Started in one step.
3. Run `scripts/sql/draft-status-access.sql` for the new permissions.
4. Check the role master.
5. Test one upload → Initiate on each side.

## Decisions (Satish, 24 Dec 2026)

1. **Initiate permissions:** by default only Floor Supervisor gets Initiate Unloading / Initiate Loading (Superadmin has every key). Other roles can view the pending lists; an admin can tick Initiate for them in the role master.
2. **Manual entries:** yes, drafts. Every inward and pull-out, by any route (Excel, paste, manual, inward without PKM), is a draft first and is initiated by the Floor Supervisor.
3. **Truck-dependent link, both ways:**
   - A pull-out that stock on the shelf cannot cover shows the GRN reference, vehicle and LR it waits for.
   - That GRN shows the pick references that need its material.
   - On the shelf = book stock the pick allocator can reach, less GIT-IN boxes. So the link lasts from upload until the GRN's boxes are put away, through Initiate.
   - Shown on Pending Pull-out and Pending Inward, on the web Inward / Pull-out detail pages, and on the mobile pull-out, GRN and picker put-away screens.
   - Queries: `GetPulloutLinksQuery`, `GetInwardLinksQuery`. API: `GET /inward/{id}/links`, `GET /pullout/{id}/links`.
4. **No-PKM inward:** a draft at upload, with the reservation made at Initiate.
