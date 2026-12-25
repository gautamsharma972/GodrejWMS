# Google Play submission pack - Godrej WMS (com.nexspire.wms)

Fill the `<...>` placeholders before pasting. Declarations in Play Console must be confirmed by the account owner.

## Before you upload
1. Redeploy the production API (gcplapi.logivue.in) from this branch. The live build returns 404 for chat and dashboard endpoints. Set `ANTHROPIC_API_KEY` and `Ai__Provider=Claude` on the server.
2. Upload the `.aab` from the EAS build page to **Internal testing** first, install it, log in, then promote.
3. If the developer account is a personal account created after Nov 2023, Play requires a closed test with 12+ testers for 14 days before production. Organization accounts skip this.

## Store listing
- **App name (<=30):** Godrej WMS
- **Short description (<=80):** Warehouse inward, picking, putaway and stock reports, plus an AI assistant.
- **Full description (<=4000):**
  Godrej WMS is the floor and management app for your warehouse.

  For pickers and floor staff
  - Record inward receipts by hand or from Excel
  - Assign PKM, confirm putaway and change locations
  - Pick outward orders (pullouts) location by location
  - Cycle count with barcode / QR scanning

  For supervisors and admins
  - Live dashboard: stock, occupancy, pending work, exceptions
  - Operational, inventory, movement and reconciliation reports with Excel export
  - Material, location and reservation lookups

  Ask Nexa, the AI assistant
  - Ask in English, Hindi, Marathi or Hinglish, by typing or voice
  - Get tables, charts and reports, and preview changes before you confirm them
  - What you can see and do depends on your role

  Accounts are created by your organization's administrator. You need a login to use the app.
- **Category:** Business. **Tags:** Business tools, Productivity.
- **Contact:** <support email>, <website>, <phone optional>
- **Privacy policy URL:** https://gcpl.logivue.in/privacy

## Graphics (in this folder)
- `app-icon-512.png` (512x512), `feature-graphic-1024x500.png`
- Phone screenshots: 2 to 8 required (16:9 to 9:16, longest side at most 2x the shortest). Capture on the emulator; crop iOS-sized shots.

## App content
- **App access:** Restricted. Provide a dedicated reviewer account per role (create `<reviewer email>` / `<password>` as a Superadmin-limited test user, do not reuse real logins). Note: Head Supervisor logins may need location permission.
- **Ads:** No. **Target audience:** 18 and over. **News app / government / health:** No.
- **Content rating (IARC):** Utility / productivity. Answer No to violence, sexual content, language, gambling, drugs, user-generated public content. Expected: Everyone.
- **Account deletion:** Accounts are provisioned by the organization admin. Deletion request: <support email>. Needs a URL on the Data safety form.

## Data safety
Data encrypted in transit: **Yes** (HTTPS only; release builds refuse non-https). Users can request deletion: **Yes** (via admin / support email). Data sold or used for ads: **No**.

| Data | Collected | Shared | Purpose |
|---|---|---|---|
| Name, email (account) | Yes | No | App functionality, account management |
| Precise / approximate location | Yes (login geofence check, when the warehouse enables it) | No | App functionality / security |
| Audio (voice) | Processed on-device speech recognition for Ask Nexa input; not stored by us | No | App functionality |
| Photos | Yes, only photos a user attaches to an Ask Nexa question; the photo is not stored, the text read from it is kept for up to 30 minutes | No. If Ask Nexa runs on Anthropic, it processes them for us as a service provider, after the user agrees | App functionality |
| Files and docs | Yes, Excel sheets a user chooses to upload | No | App functionality |
| Other user content: chat messages to Ask Nexa | Yes | No. If Ask Nexa runs on Anthropic, it processes them for us as a service provider, after the user agrees | App functionality |
| App activity / warehouse transactions | Yes | No | App functionality |

Confirm the voice row with your legal owner: on Android, speech recognition may be performed by Google's service.

## Permissions to justify (declared in app.json)
CAMERA (barcode/QR scan, photos for Ask Nexa), ACCESS_FINE/COARSE_LOCATION (geofenced login), RECORD_AUDIO (voice questions), INTERNET, VIBRATE, READ/WRITE_EXTERNAL_STORAGE (maxSdk 32, saving exports). No background location.

## Privacy policy
Use `docs/app-store/PRIVACY_POLICY.md` for both stores.

## Location permissions declaration (Play deadline: 28 Jan 2027)
App content > Location permissions. Tick **Other** and use:

- **Feature:** Sign-in location check. A warehouse can require staff to be on site when they sign in.
- **Precise location reason:** The app reads the phone's location once, in the foreground, when the user presses Sign in. The server compares it with the warehouse's own position and an allowed radius set in metres, then discards it. Approximate location can be off by a kilometre or more, so it cannot tell whether a person is at the warehouse or somewhere nearby, and staff on site would be refused. The app does not use location at any other time, does not track users and does not request background location.

## Sent to Google on 25 Dec 2026
- **Location permissions declaration:** saved with the text above.
- **Data safety form:** sent for review. It declares name, email address, user IDs, approximate and precise location, photos, files and docs, app interactions and other user-generated content. Nothing is shared. Only location is marked ephemeral.

Still to change once `https://gcpl.logivue.in/privacy` is live:
- **Privacy policy** link. It still opens `https://www.nexspiretech.in/Privacy`, which covers that website only.
- **Data safety > data deletion:** answer Yes and add the same link. Left blank for now because the page was not live.

## Release notes (1.3.0, build 24)
<en-IN>
- New dashboard and reports for managers, with Excel export
- Ask Nexa: ask about stock, picking and put-away by typing, voice or photo
- You choose whether Nexa may use an outside AI company
- Faster inward, put-away and picking screens
- Fixes and stability improvements
</en-IN>
