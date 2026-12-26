# 3D Warehouse View: plan for review

Status: **implemented on 26 Dec 2026** (local, not committed, not deployed). See "Implementation notes" at the end.
Written: 26 Dec 2026 (go-live day).

## 1. What you get

A 3D model of the GCPL warehouse, built from live WMS data, on the web and in the mobile app:

- **Layout:** racks, floor areas, gangways, the cage and export area, the free pallet area, the office and the staging strips. They sit in the same places as on the Warehouse Heatmap.
- **Stock:** every pallet drawn with its real load. Cartons on a wooden pallet, stacked to the location's real fill.
- **Labels on the cartons:** material code, material description and PKM.
  - When one location holds more than one material code, or more than one PKM, each one gets its own carton block with its own label.
- **Walk mode:** walk through the gangways at eye height.
- **Lift mode:** rise up to any rack level, up to level 6, and read what is on each pallet at that height.
- **Tap a pallet:** a details panel opens with what is on it and what is moving in or out.
- **Colours switch:** natural carton colours, or heatmap colours (Fill, Stock age, Status), using the heatmap's own bands.

## 2. What exists today (read from the code and the dev database)

| Item | Where | Notes |
|---|---|---|
| Warehouse Heatmap page | `Web/Components/Pages/Racks/Heatmap.razor` (`/heatmap`, permission `Menu.ViewRacks`) | Draws the whole building from above. |
| Floor plan grid | `Application/Features/Racks/Queries/GetFloorPlan.cs` | Floor areas (Rack.MapRow / MapOrder) and layout blocks on one row grid. The cross gangway sits after column 27 (`FloorPlanGangway`). |
| Layout blocks | `Domain/Entities/FloorLayoutBlock.cs` | Gangway (16), Free area (1), Cage and export (1), Office (1). Width in cells, row span. |
| Location cells and fill | `GetWarehouseHeatmap.cs` and `Application/Common/LocationFill.cs` | One row per location: column, level, zone, type, fill, pallets used, boxes, materials. `LocationFill` is the same source put-away and the Floor Map use. |
| Pallets of a floor location | `LocationFill.PalletsOf` | One entry per pallet, split by material. It does not split by PKM yet. |
| Rack row order | inside `Heatmap.razor` (`RackRowList`, `RackRows`) | One row per rack name (A = A, A1; B = B, B1, B2 …), drawn from the south, gangway after column 27. **This logic lives only in the web page today.** |
| Rack dimensions | `Racks.ShelfLengthMm / ShelfWidthMm / ShelfHeightMm` | Filled for all 77 racks: 1200×1000×1680 (47), 2000×2500×3600 (28), 1000×1200×1680 (2). Used as real sizes in 3D. |
| Mobile app | Expo, `mobile/src/app` | No heatmap or floor map screen yet. `react-native-svg` is installed. No WebView and no 3D library. |
| Standalone 3D page | not found on this machine | The plan reuses its look: wooden pallets, mixed carton sizes, full and part loads, the Fill colours switch. **I need its file** (see section 11). |

Live size, dev database:

- **Rack locations:** 5,642, levels 1–6, 1 pallet each.
- **Floor locations:** 891, with 2,735 pallet places.
- **Racks:** 77; 27 have a Map row, the rest are placed by rack name.
- **Stock rows:** 4,370, one per material + PKM per location, across 4,292 locations. At most 7 material/PKM groups in one location.

## 3. Where it lives in the web app

- **New page:** `Warehouse 3D` at `/warehouse-3d`, under the racks menu next to Floor Map and Heatmap.
  - Same permission as the heatmap (`Menu.ViewRacks`).
  - Same warehouse picker (`WarehouseSelect`).
- **"View in 3D" button** on the Heatmap page. It opens the 3D page at the same warehouse and filters. Clicking a heatmap square while in 3D flies the camera to that location.
- **Toolbar,** mirroring the heatmap's: Colours (Natural / Fill / Stock age / Status), View level, Location type, Zone, Find material, Go to location, Walk / Lift / Overview, Refresh.

## 4. How it reads live data: one layout, three views

The 3D view must never disagree with the Heatmap or the Floor Map. So:

1. **Move the rack row and gangway logic out of `Heatmap.razor`** into a new Application query, `GetWarehouseLayoutQuery(warehouseId)`.
   - It returns every rack strip and floor area with a grid position (row, start cell, columns, levels), the gangway positions, and the layout blocks from `GetFloorPlan`.
   - The 2D heatmap is switched to use it, so 2D and 3D read one layout.
   - A regression test checks the heatmap draws exactly as today.
2. **New query `GetWarehouse3DQuery(warehouseId)`.** It reuses `LocationFill.LoadAsync`, the same call the heatmap makes, and returns per location:
   - code, rack, column, level, zone, type, active, max pallets, pallets used, fill %, heatmap bands for Fill / Stock age / Status;
   - **contents grouped by material + PKM:** material code, description, PKM, boxes, and kind (in stock / reserved, i.e. GIT-IN / waiting pick, i.e. GIT-OUT);
   - for floor locations, the pallet split: each material at its own floor pallet size, as `PalletsOf` does today, but also split by PKM inside the pallet.
3. **Rack and floor sizes in metres** come from `ShelfLengthMm / WidthMm / HeightMm`. A floor location uses its type's pallet footprint. Gangway and aisle widths are settings with sensible defaults (gangway 3.5 m, rack aisle 3.0 m), so the model can be tuned to the real building without a code change.
4. **Data endpoints, one query, two doors:**
   - **Web:** a small JSON endpoint inside the web app, `/api/warehouse-3d/{warehouseId}`, using the signed-in cookie and the `Menu.ViewRacks` check. The browser fetches it directly. That avoids pushing ~1 MB through the Blazor connection.
   - **Mobile:** `GET /warehouse-3d/{warehouseId}` on PickersApi with the same permission check.
5. **Freshness.** Data loads when the page opens, plus on Refresh, plus an automatic reload every 5 minutes while the page is open. It is not pushed live.

**Schema:** no database change is needed.

## 5. What is drawn

- **Racks:** uprights and beams per bay, level heights from the rack's shelf height, one pallet place per location.
  - Rack names A to Q drawn back to back as on the heatmap (A, A1; B, B1, B2 …), 5 or 6 levels as the data says. A1–Q1 have 6.
  - Inactive locations are greyed.
- **Floor areas:** F01–F27 and F-01 beside the office. Each location is drawn with its 3 (or Max Pallets) pallet places side by side.
- **Blocks:**
  - gangways as marked floor;
  - the cage and export area as a fenced block;
  - the free pallet area as a marked zone;
  - the office as the L-shaped building;
  - staging strips along both sides.
  - None of them hold stock.
- **Pallet loads:**
  - **Carton stack:** wooden pallet with a carton stack whose height follows the fill (full, part, empty). Carton size varies by material so mixed sizes show.
  - **Labelled carton block:** one per **material + PKM** group in the location, sized by its share of the boxes. Example: a floor location with A (PKM 11/2026), A (PKM 12/2026) and B shows three labelled blocks.
  - **Label:** material code (large), description (short, cut to fit) and PKM. Printed on the front face of each block.
  - **Open movements:** reserved (GIT-IN) cartons drawn see-through with a dashed outline; waiting-pick (GIT-OUT) cartons with an orange edge.
- **Colours switch:** Natural cartons, or the heatmap's own five bands (green to red), with the same legend text, for Fill, Stock age or Status.

## 6. Walk and lift mode

- **Overview:** orbit, pan and zoom over the whole building, with a north arrow.
- **Walk:** first-person at 1.7 m eye height, kept inside the gangways and aisles (the racks block movement).
  - **Web:** W A S D or the arrow keys to move, the mouse to look.
  - **Mobile:** an on-screen joystick (left) and drag to look (right).
  - **Mini-map** in the corner (the 2D heatmap plan) showing where you stand. Tap it to jump there.
- **Lift (simulate going up):** in an aisle, raise or lower the view like an order picker.
  - **Controls:** Level 1 … Level 6 buttons, plus up/down (Q / E on web, a slider on mobile).
  - **Level badge:** "Level 4 · code ending -04" shows the current height.
  - **At each level:** the pallets at that height are highlighted, and their carton labels face you, so you can read what is stored on level 6.
- **Go to location / Find material:**
  - **Go to location:** type a code (for example `E-49-05`) and the camera walks or lifts to that place and opens its details.
  - **Find material:** highlights every carton block of that material (others dimmed, as on the heatmap) and gives a list to step through.

## 7. What tapping a pallet shows

A side panel on the web, or a bottom sheet on mobile:

- Location code, rack or floor area, level (with code ending), zone, location type, active or not.
- Fill: pallets used / max, or boxes / capacity with %, the same text as the heatmap tooltip.
- One row per material + PKM: material code, description, PKM, boxes, and in stock / reserved / waiting pick.
- Open put-aways (GIT-IN GRN numbers) and open picks (GIT-OUT pullout numbers).
- **Links:**
  - **Web:** open the rack map or Floor Map at this location, open Location Stock, print the location label.
  - **Mobile:** the same where a screen exists.
- **Read-only.** It changes nothing in stock.

## 8. Mobile: same view, one code base

Your rule is that web and mobile stay replicas. The safest way to keep a 3D view identical on both is to **write the 3D viewer once and run it in both**:

- **Viewer:** a JavaScript module using three.js, saved as a fixed copy in the repo, the same way `jsQR` is kept today.
  - **Web:** the 3D page hosts it directly.
  - **Mobile:** a new screen hosts it inside a WebView. The app passes the sign-in token to the viewer through a message, never in the URL.
  - **Taps and the details panel** are passed back to the native app so the bottom sheet and links feel native.
- **One copy of the viewer files** is linked into both the web app and the API project (served from PickersApi for the app). So there is one copy and no drift.
- **Native module needed:** `react-native-webview` is a native module, so **a new APK and iOS build are required** (one store release). The installed 1.3.0 app keeps working and simply has no 3D screen.
- **The other option** is a native React Native 3D rewrite (expo-gl + three). Not recommended: it means two copies of every 3D feature, which breaks the replica rule over time.

## 9. Performance

Numbers to handle: 5,642 rack places plus 2,735 floor pallet places (8,377 pallets), up to ~4,400 labelled carton blocks, and the rack steel.

- **Instanced drawing.** Each kind of object (upright, beam, pallet, carton block, floor tile) is drawn as one instanced mesh. About 10–15 draw calls for the whole building instead of tens of thousands. This is what makes it run on phones.
- **Labels only near you.**
  - **When labels show:** they are drawn only for carton blocks within about 15 m (walk/lift) or when zoomed in close (overview), about 200–400 at a time. Far away, the cartons show colour only.
  - **Cache:** each label image is drawn once per material + PKM and cached.
- **Phones:**
  - screen resolution capped at 2×;
  - no real-time shadows (baked floor shading instead);
  - simpler rack steel when far away;
  - 30 fps target on mid-range Android, 60 on desktop.
- **Payload:** compact arrays instead of named fields, about 0.6–0.9 MB raw, about 100–150 KB compressed. Loaded once per warehouse and kept until Refresh.
- **Server cost:** the same `LocationFill` load the heatmap already makes, plus the layout query. No new database load pattern.
- **Test devices:** a low-end Android (the pickers' handsets), the emulator, an iPhone, and Chrome on an office PC.

## 10. Build order and effort

Effort is for one developer, in working days.

| Step | Work | Days |
|---|---|---|
| 1 | Move the rack layout into `GetWarehouseLayoutQuery`; switch the 2D heatmap to it; regression test that the heatmap is unchanged | 2–3 |
| 2 | `GetWarehouse3DQuery` (contents by material + PKM, floor pallet split by PKM); web and API endpoints; tests on MySQL | 2–3 |
| 3 | 3D viewer: building, racks, floor areas, blocks, pallets and carton blocks from the data; colour switch; legend | 5–7 |
| 4 | Labels with distance limits; tap and details panel; Go to location; Find material | 3–4 |
| 5 | Walk mode with collision, lift mode up to level 6, mini-map | 3–4 |
| 6 | Mobile screen (WebView host, touch joystick and lift slider, bottom sheet), new APK / iOS build | 3–5 |
| 7 | Phone performance tuning, full test suite, web and emulator walkthrough, user guide page | 2–3 |
| | **Total** | **20–29 days (about 4–6 weeks)** |

- **Release plan:** web and mobile are released together (replica rule). Until then, the 3D page can stay hidden behind its menu permission.
- **No commit, publish or APK** without your OK, as usual.

## 11. Needed from you

1. **The standalone 3D page file** (or where it is saved). It wasn't found on this machine. Its look (pallets, cartons, the Fill colours switch) becomes the starting point.
2. **Real widths:** gangway and aisle widths, and the staging strip width, if you want the model to match the building closely. Otherwise the defaults in section 4 are used.
3. **Release timing:** confirm that 3D can wait for the next mobile store release.

## 12. Risks

| Risk | Control |
|---|---|
| 3D and the 2D heatmap disagree on layout | One shared layout query (step 1), regression test on the heatmap |
| Labels unreadable or slow on phones | Distance-limited labels, cached label images, phone test device in step 7 |
| Older or low-end handsets struggle | Instancing, capped resolution, no shadows; the 2D heatmap remains as the light view |
| Data looks stale | Refresh button, 5-minute reload, "as of" time shown in the toolbar |
| Native module needs a store build | Planned into step 6; the current app keeps working without the screen |

## 13. Implementation notes (26 Dec 2026)

**Where things are:**

| Part | Files |
|---|---|
| Shared rack row order (moved out of the Heatmap page; the Heatmap now uses it) | `Application/Features/Racks/WarehouseRackRows.cs` |
| 3D model query | `Application/Features/Racks/Queries/GetWarehouse3D.cs` (reuses `GetFloorPlan`, `LocationFill` and the heatmap's band rules) |
| Web data endpoints (cookie) | `Web/Warehouse3DEndpoints.cs`: `/api/warehouse-3d/warehouses`, `/api/warehouse-3d/{id}` |
| App data endpoints (token) | `PickersApi/Endpoints/Warehouse3DEndpoints.cs`: same two paths under `/api` |
| Viewer (one copy, web and app) | `Web/wwwroot/viewer3d/` (`index.html`, `viewer.css`, `viewer.js`, `lib/three.module.min.js` = three.js 0.188.0, MIT). The API copies it at build and serves it at `/viewer3d`. |
| Web page | `Web/Components/Pages/Racks/Warehouse3D.razor` (`/warehouse-3d`), menu entry under Warehouse Heatmap, "View in 3D" on the Heatmap, search entry |
| Mobile screen | `mobile/src/app/warehouse-3d.tsx` (web view), "Warehouse 3D" tile on the worker home, "3D view" quick action on the manager home |
| Tests | `tests/GodrejWMS.Infrastructure.Tests/Warehouse3DTests.cs` |

**Assumptions used (the three questions in section 11 are still open):**
1. **No standalone 3D page was found.** The look was built new from this plan's description: wooden pallets, cardboard cartons, full and part loads by fill, a Colours switch.
2. **Sizes are defaults** (settings at the top of `viewer.js`):
   - gangway 3.5 m, rack aisle 3.0 m, staging strips 4 m;
   - location pitch 1.35 m, rack level 1.75 m;
   - floor location 3.9 m deep, with its pallets one behind the other.
   - The rack master sizes were not used, because they are inconsistent: rack A1 is listed as 2000×2500×3600 while A, B1 etc. are 1200×1000×1680.
3. **Release:** web and app go together. The app needs the new build that includes `react-native-webview` (a debug build was installed on the emulator; no store build was made).

**Added on request: reach truck in Lift mode.**
- **The truck:** in Lift mode you ride a red reach truck with a blue wire-mesh cage on its forks, built in the viewer after the photos supplied (no image files are used).
- **Going up:** the mast extends as the cage rises from the ground to level 6 (code ending -02 to -06). The cage floor sits about 0.5 m below the level's beam, so the operator looks straight at the pallet.
- **The view:** it tilts slightly down so the cage front stays in sight. The truck stands 1.35 m off the rack face, so it fits the 3 m aisle.

**Differences from the plan:**
- **Details panel:** drawn by the viewer itself on both web and app (a bottom sheet on phones), not by native app code. This keeps the two identical.
- **Links:** only the web has them.
- **Refresh:** data is refreshed on Refresh, every 5 minutes, and when the warehouse is changed.
- **Response size:** the model is about 1.9 MB of JSON, sent gzip-compressed.
- **Office:** drawn as a single block where the floor plan places it (beside F01), not as the heatmap's L shape.
