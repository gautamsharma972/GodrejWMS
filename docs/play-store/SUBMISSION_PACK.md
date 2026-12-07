# Google Play submission pack - Godrej WMS (in.logivue.gcpl.wms.pickers)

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
- **Privacy policy URL:** <host the draft below and paste the URL>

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
| Photos / camera | Camera used for scanning only; images not collected | No | - |
| Other user content: chat messages to Ask Nexa | Yes | **Yes, processed by Anthropic** as a service provider | App functionality |
| App activity / warehouse transactions | Yes | No | App functionality |

Confirm the voice row with your legal owner: on Android, speech recognition may be performed by Google's service.

## Permissions to justify (declared in app.json)
CAMERA (barcode/QR scan), ACCESS_FINE/COARSE_LOCATION (geofenced login), RECORD_AUDIO (voice questions), INTERNET, VIBRATE, READ/WRITE_EXTERNAL_STORAGE (maxSdk 32, saving exports). No background location.

## Privacy policy draft
**Godrej WMS - Privacy Policy** (<company name>, <address>, <contact email>; effective <date>)

1. **Who we are.** The app is provided to employees and contractors of organizations that use Godrej WMS. The organization controls its accounts and data.
2. **What we collect.** Account details (name, email, role); warehouse transactions you perform; your device location at login when your warehouse enables geofencing; questions you send to Ask Nexa and the answers; technical logs.
3. **Camera and microphone.** The camera is used only to scan codes. The microphone is used only when you tap the voice button; audio is converted to text by the device's speech service and is not stored by us.
4. **AI assistant.** Your question and the data needed to answer it are sent to our AI provider (Anthropic) to produce the reply. Access follows your role. We do not use your data to train models.
5. **Sharing.** We do not sell data. We share it only with service providers that run the app (hosting, AI provider) and as required by law.
6. **Security.** Data is encrypted in transit. Sign-in tokens are stored in the device's secure storage.
7. **Retention and deletion.** Data is kept while the account is active and as your organization requires. Ask your administrator or <contact email> to delete an account.
8. **Children.** Not intended for anyone under 18.
9. **Changes.** We will post updates here.

## Release notes (first release)
Dashboard and reports for admins, Ask Nexa AI assistant with saved chats, faster inward and putaway.
