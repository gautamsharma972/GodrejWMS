# Pending Inward / Pending Pull-out: manual test script

For: whoever runs the tests and takes the screenshots for the client.
System: dev web http://localhost:5129, dev API http://localhost:5130, database GodrejWMS (prepared on 24 Dec 2026).
📸 marks a screenshot point. Name each file with the test number, for example `T03-priority.png`.

## Before you start

| Item | Value |
|---|---|
| Initiate Unloading / Initiate Loading | `supervisor1@godrejwms` (Floor Supervisor): by default only Floor Supervisor may initiate |
| Other web steps | `headsupervisor@godrejwms` (Head Supervisor): sees the pending lists, cannot initiate |
| Mobile picking / put-away steps | `picker1@godrejwms` (Pickers): sees the pending lists, cannot initiate |
| Mobile app | The current development build from `mobile/`, pointed at the dev API. **The installed APK does not have these screens yet.** |
| Warehouse | GCPL |
| Demo files | `docs/draft-status-demo-files/` (W1–W4, used in tests 11, 12 and 14) |

**What changed:** every inward and pull-out (Excel upload, manual entry, inward without PKM) is first saved as *Pending*.
Nothing touches stock until a Floor Supervisor presses **Initiate Unloading** (inward) or **Initiate Loading** (pull-out).
A pull-out that stock cannot cover names the GRN, vehicle and LR it waits for, and that GRN names the pull-out back.

### Demo data already in the database

Waiting for you (still pending):

| Reference | Truck / destination | Lines | What it shows |
|---|---|---|---|
| GRN-20261224-000001 | MH14DM0011 | 40000002 × 40 (OCT 2026) | **Priority** truck: PICK-20261224-000001 is short of this material |
| GRN-20261224-000002 | MH14DM0012 | 40057135 × 20, 40063637 × 15 | Normal truck |
| GRN-20261224-000003 (No PKM) | MH14DM0013 | 40000004 × 25 | **Possible priority** (no-PKM truck matched by material code) |
| GRN-20261224-000004 | MH14DM0015 | 40063637 × 10, 40057135 × 8 | Put-away, Refresh Put-away and reject after Unloading Completed |
| PICK-20261224-000001 | MH12DM0001 → PUNE DC | 40000002 × 30, 40057135 × 10 | 30 boxes short, waiting for truck GRN-20261224-000001 |
| PICK-20261224-000002 | MH12DM0002 → MUMBAI DC | 40057135 × 45, 40063637 × 20 | In stock: Initiate Loading |
| PICK-20261224-000003 | MH12DM0003 → NASHIK DC | 40063637 × 5, 40000004 × 10 | Reject while pending |
| PICK-20261224-000004 | MH12DM0004 → NAGPUR DC | 40057135 × 30, 40063637 × 12 | Picking: extra boxes and the remainder move warning |

Already finished, for "after" screenshots:

| Reference | State |
|---|---|
| GRN-20261224-000005 | Rejected while pending: no put-aways, no stock change |
| GRN-20261224-000006 | Initiated: a second Initiate at the same moment was refused with "This order has already been initiated." |
| PICK-20261224-000005 (SATARA DC) | Initiated; picked 32 of 30 (2 extra boxes taken off stock at submit); 17 left-over boxes moved from G-22-02 to E-44-05 after the warning, reason "Location has room physically"; Loading Completed; Reject refused |

Run the tests in order. Some of them use orders that earlier tests change.

---

## A. Web

### T01 Menu, home cards and who may initiate
1. Log in to the web as the head supervisor.
2. Open the side menu. **Expected:** *Pending Inward* (truck icon) sits just above *Picker Put-away*, and *Pending Pull-out* sits just above *Picker Pick-list*.
3. Open Home. **Expected:** the Pending Inward and Pending Pull-out cards show a count badge (4 and 4 before you start).
4. Open Pending Inward. **Expected:** the list shows, but there is **no Initiate Unloading button** (the head supervisor may view, not initiate).
5. Log out and log in as `supervisor1@godrejwms`. **Expected:** the Initiate buttons are there. **Use this login for every Initiate step below.**
📸 Menu, home cards, and the list with and without the button.

### T02 Upload saves a pending order only (manual entry)
1. Open **Inward** (`/inward`). Enter one manual line: 40063637, 3 boxes, PKM NOV|2026, vehicle MH14DM0041, LR LR-DEMO-041, received from GCPL MALANPUR. Submit.
2. **Expected:** the result says **"Saved as Pending Inward"**, gives a GRN number, and, for the Floor Supervisor login, an **Initiate Unloading** button. There is no put-away list, and Start Putaway / Confirm are not shown.
📸 The pending banner.
3. Open **Pending Inward**. **Expected:** the new GRN is in the list.
4. Leave it pending (it is used again in T05).

### T03 Priority trucks
1. Open **Pending Inward**.
2. **Expected:**
   - GRN-20261224-000001 is first, highlighted, with a red **Priority** pill and "Needed by PICK-20261224-000001 · MH12DM0001 → PUNE DC · 30 short".
   - GRN-20261224-000003 shows a yellow **Possible priority** pill (no-PKM truck) and "Needed by PICK-20261224-000003 · MH12DM0003 → NASHIK DC · 10 short".
   - The other trucks show **Normal**.
3. Click the arrow on a row. **Expected:** its lines open.
📸 The whole list.

### T04 Truck-dependent stock on Pending Pull-out
1. Open **Pending Pull-out**.
2. **Expected:**
   - PICK-20261224-000001: **30 box(es) short**, "Waiting for truck GRN-20261224-000001 · MH14DM0011 · LR LR-DEMO-011".
   - PICK-20261224-000003: **10 box(es) short**, "Waiting for truck GRN-20261224-000003 · MH14DM0013 · LR LR-DEMO-013".
   - PICK-20261224-000002 and PICK-20261224-000004: **In stock**.
📸 The whole list.

### T05 Initiate Unloading
1. On **Pending Inward**, press **Initiate Unloading** on GRN-20261224-000001 and confirm.
2. **Expected:** a success message with links to the put-away screen and to the GRN. The GRN leaves the list, and the badge count drops by one.
3. Open the GRN from the link. **Expected:** status *Locations reserved* (no longer *Pending Inward*), the line "Unloading initiated … by headsupervisor@godrejwms", and put-away rows with locations.
📸 The success message and the GRN detail.
4. Back on **Pending Pull-out**. **Expected:** PICK-20261224-000001 still waits for GRN-20261224-000001, now marked **unloading**: the boxes are in stock as GIT-IN but not on the shelf yet.
   The link disappears once the picker has put the boxes away (T16).

### T06 Initiate twice (two screens)
1. Open the GRN you created in T02 in **two browser tabs** (Inward detail, or Pending Inward in both).
2. Press **Initiate Unloading** in tab 1, then in tab 2 without refreshing.
3. **Expected:** tab 1 succeeds; tab 2 shows **"This order has already been initiated."** Only one set of put-aways exists.
📸 The tab 2 message.

### T07 Initiate Loading
1. On **Pending Pull-out**, press **Initiate Loading** on PICK-20261224-000002 and confirm.
2. **Expected:** a success message, and the order leaves the list. On the pull-out detail, the picks (locations and boxes) are shown and the stock is reserved for picking.
📸 The success message and the pull-out detail.

### T08 Reject while pending
1. Open PICK-20261224-000003 (Pull-out detail). **Expected:** a *Pending Pull-out* status, with **Initiate Loading** and **Reject** buttons.
2. Press **Reject**, give a reason, confirm. **Expected:** it is rejected, and no stock changed (there were no picks).
📸 The rejected detail.
3. Open GRN-20261224-000005. **Expected:** Rejected, no put-aways (an inward rejected while pending).

### T09 Reject is blocked after Loading Completed / Unloading Completed
1. Open PICK-20261224-000005. **Expected:** Loading Completed, and **no Reject button**.
📸 The detail without Reject.
2. Inward side: after M07 (put-away of GRN-20261224-000004) and its **Unloading Completed** on Picker Put-away, open GRN-20261224-000004. **Expected:** no Reject button. Before Unloading Completed, Reject is still offered.

### T10 Picking: extra boxes and the remainder move warning (web)
Use PICK-20261224-000004 (initiate it first from Pending Pull-out). Log in as a picker, or stay as head supervisor, and open **Picker Pick-list** (`/pullout-picker`).
1. Choose the 40057135 pick. Enter **2 more boxes than planned**. Choose to move the boxes left at the source to **E-44-05** (it already holds another material and is full).
2. Press Submit. **Expected:** a yellow **warning** explains the other material and the over-capacity count. **Nothing is saved yet.**
📸 The warning.
3. Choose a reason (for example *Location has room physically*, or *Other* with text) and press **Submit again**.
4. **Expected:** a success message saying the extra boxes were taken off stock at once and the left-over boxes were moved now. Location E-44-05 shows the moved boxes.
📸 The success message.
5. Press **Loading Completed** on the Picker Pick-list. **Expected:** no extra stock change. The moved boxes stay in E-44-05.

### T11 Excel upload makes pending orders (demo files W1 and W2)
1. **Inward** → Upload Excel → `W1-unloading-sheet-MH14DM0021.xlsx`. **Expected:** the workbook summary says the GRN was **saved as Pending Inward**.
2. **Pull-out** → Upload Excel → `W2-loading-sheet-MH12DM0005.xlsx`. **Expected:** **saved as Pending Pull-out**, and the order appears on Pending Pull-out.
📸 Both summaries.

### T12 Duplicate checks
1. Upload `W1-unloading-sheet-MH14DM0021.xlsx` again. **Expected:** the sheet is skipped as a duplicate; no second GRN.
2. Upload `W3-loading-sheet-same-truck-written-differently.xlsx`. It has the same truck written as "mh-12 dm 0005" and the destination "kolhapur dc".
   **Expected:** the sheet is skipped: "Already pulled today as PICK-… for the same Destination … and Vehicle No …". Spaces, dashes and capital letters are ignored.
📸 Both messages.
3. "Today" is the Indian day (midnight IST). The same truck can be uploaded again tomorrow.

### T13 Refresh Pick / Refresh Put-away icons
1. Open an initiated pull-out that is not yet Loading Completed (for example PICK-20261224-000002). **Expected:** a small refresh icon next to the picks (**Refresh Pick**). Press it: picks not yet picked are re-planned; picked rows stay.
2. Open GRN-20261224-000002 after initiating it. **Expected:** a small **Refresh Put-away** icon. Put-aways already confirmed stay.
3. With a user whose role does not have *Refresh Pick* / *Refresh Put-away* (Roles & Permissions screen), the icons are not shown.
📸 Each icon.

### T14 SAP material import errors (demo file W4)
1. Open **Material Master** → Import → `W4-sap-material-master-with-errors.xlsx`.
2. **Expected:** a red banner **"Nothing was saved: correct the rows below…"**, and one line per problem, each with its row number:
   - the row with a blank description;
   - the two rows whose numbers end in the same 8 digits (49990003);
   - the row "ABC" (no material code in its last 8 characters).
   No material from the file is created, not even the valid first row.
📸 The error list.

### T15 Initiate is blocked during a cycle count
1. **Cycle Count → Schedule**: schedule a small count (for example rack A only) that starts now and ends in an hour.
2. On **Pending Inward**, press **Initiate Unloading** on any pending GRN. **Expected:** refused with "A cycle count (CC-…) is in progress for this warehouse…". The GRN stays pending.
3. Try an upload on Inward. **Expected:** refused with the same message.
4. Pending orders do not stop you scheduling the count (step 1 worked even though pending orders exist).
📸 The refusal.
5. **Cycle Count → Batches**: open the batch and **Drop** it, so the other tests can go on.

### T16 GRN ↔ pick reference link on the detail pages
1. Open PICK-20261224-000001 (Pull-out detail). **Expected:** a panel **Waiting for inward trucks**: material 40000002, 30 short, GRN-20261224-000001, vehicle MH14DM0011, LR LR-DEMO-011, status *Being put away* (after T05) or *Pending Inward* (before).
2. Click the GRN link. **Expected:** the GRN detail has a panel **Pull-outs waiting for this GRN**: PICK-20261224-000001, MH12DM0001, PUNE DC, 30 short.
📸 Both panels.
3. Put away GRN-20261224-000001 on Picker Put-away (web or mobile). **Expected:** both panels are gone, and PICK-20261224-000001 shows **In stock** on Pending Pull-out.
📸 The pull-out without the panel.

---

## B. Mobile app

Log in as `supervisor1@godrejwms` (Floor Supervisor) for M01–M04 and M08, and as `picker1@godrejwms` for picking and put-away (M05–M07).
A picker sees the pending lists but has no Initiate button.

### M01 Home tiles
1. Open the app home (Picker Workspace).
2. **Expected:** **Pending Inward** ("Trucks waiting - Initiate Unloading") and **Pending Pull-out** ("Orders waiting - Initiate Loading") tiles, each with the count of waiting orders. Log in as the head supervisor: the admin home shows the same tiles.
📸 The home screen.

### M02 Pending Inward list and Initiate Unloading
1. Tap **Pending Inward**. **Expected:** the same trucks as the web, with the priority ones first, their *Priority* / *Possible priority* labels, and "Needed by PICK-… · vehicle → destination · short".
2. Tap a card to open its lines.
3. Tap **Initiate Unloading** on GRN-20261224-000002 and confirm the alert. **Expected:** a notice with a link; the truck leaves the list; the web Pending Inward shows the same.
📸 The list and the notice.

### M03 Pending Pull-out list and Initiate Loading
1. Tap **Pending Pull-out**. **Expected:** short boxes and "Waiting for truck GRN-… · vehicle · LR …" exactly as on the web (T04).
2. Initiate Loading on any order still pending. **Expected:** a notice, and the order now appears in the pick list.
📸 The list.

### M04 Pending banner on the pull-out detail
1. Open an order that is still pending (from the pull-out queue, or upload one on the web first).
2. **Expected:** a pending banner with an **Initiate Loading** button. Picking actions are not offered until it is initiated.
📸 The banner.

### M05 Pick with extras and the remainder warning
Use a pull-out initiated in M03 or T07 with a pick that leaves boxes at the source.
1. Open the pick, enter 2 more boxes than planned, and choose to move the left-over boxes to a full location that holds another material (for example E-44-05).
2. Tap Submit. **Expected:** a warning box with reason chips and *Other*; nothing is saved.
3. Choose a reason chip and tap **Submit again**. **Expected:** the confirmation says the boxes were moved and the extras taken as soon as you submitted.
📸 The warning and the confirmation.

### M06 Refresh Pick / Refresh Put-away icons
1. Open an initiated pull-out that is not Loading Completed. **Expected:** a small **Refresh Pick** icon in the header.
2. Open **Picker put-away** for GRN-20261224-000004 (initiate it first). **Expected:** a small **Refresh Put-away** icon.
📸 Each icon.

### M07 Put-away, then reject is blocked (pairs with T09)
1. Put away every line of GRN-20261224-000004 in **Picker put-away**.
2. On the web **Picker Put-away** (`/inward-picker`), press **Unloading Completed** for it, then check that Reject is gone (T09 step 2).

### M08 GRN ↔ pick reference link
1. Open PICK-20261224-000001 from the pull-out queue. **Expected:** a card **Waiting for inward trucks** with GRN, vehicle and LR. Tap the GRN.
2. **Expected:** the GRN screen has a card **Pull-outs waiting for this GRN** naming PICK-20261224-000001. The Picker put-away screen of that GRN shows the same card at the top.
📸 Both cards.

---

## What to send the client

One screenshot per 📸, in test-number order. Note any step whose result differs from **Expected** with its test number, the reference number and the screen.
