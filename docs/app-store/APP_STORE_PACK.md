# App Store submission pack - Godrej WMS (com.nexspire.wms)

Seller: Nexspire Tech LLP. Version 1.3.0.

## Before you submit
1. **Production server** (`gcplapi.logivue.in`) runs the latest `feature/floor-locations`. The reviewer uses it.
2. **Which AI does production use?** Check `Ai__Provider` on the server. Both work: the app asks the server, and asks the user for permission only when an outside company (Anthropic or OpenAI) is used (Guideline 5.1.2(i)). The answer changes two rows under App Privacy below.
3. **Privacy policy** opens at https://gcpl.logivue.in/privacy once the website is updated. Have a lawyer review it. To change it, edit `PRIVACY_POLICY.md` and `src/GodrejWMS.Web/wwwroot/privacy.html` together.
4. **Reviewer account** works from anywhere: a test user in a test warehouse with the location check off, and no real client data.
5. Letter from Godrej that Nexspire may use its name and brand.

## App information
| Field | Text |
|---|---|
| Name | Godrej WMS |
| Subtitle (30) | Inward, picking and stock |
| Category | Business (second: Productivity) |
| Age rating | Answer No / None to every content question. The AI assistant answers warehouse questions only. |
| Price | Free, no in-app purchases |
| Privacy policy | https://gcpl.logivue.in/privacy |
| Support link | https://gcpl.logivue.in/privacy#who-is-responsible (has the contact email) |
| Copyright | 2026 Nexspire Tech LLP |

**Promotional text (170)**

Run your warehouse floor from your phone: receive trucks, put stock away, pick orders and count racks. Ask Nexa for stock, charts and reports in plain language.

**Keywords (100)**

warehouse,inventory,stock,putaway,picking,GRN,dispatch,cycle count,barcode,scanner,logistics

**Description**

Godrej WMS is the floor and management app for warehouses that run on the Godrej WMS platform.

FOR FLOOR TEAMS
- Receive trucks and record goods, by hand or from an Excel sheet
- Put stock away to the right location, and report damage, shortage or excess
- Pick outward orders location by location
- Count racks and correct stock, with barcode and QR scanning

FOR SUPERVISORS AND MANAGERS
- See occupancy, stock age and pending work at a glance
- Look up any material, location or order
- Open stock, movement and performance reports, and export them to Excel

ASK NEXA, THE AI ASSISTANT
- Ask in English, Hindi, Marathi or Hinglish, by typing or by voice
- Get answers as tables and charts
- Send a photo of a loading sheet and check what was read before anything is prepared
- Nothing is saved until you press Confirm

What you see depends on your role. You need an account from your organisation's administrator to use this app.

**What's new**

First release on the App Store.

## Screenshots (`screenshots/`)
| Set | Size | Files |
|---|---|---|
| `iphone-6.9/` | 1320 x 2868 | dashboard, Nexa, put-away, inventory, floor tasks |
| `iphone-6.3/` | 1206 x 2622 | the same five, resized; this is the set uploaded to App Store Connect |
| `ipad-13/` | 2064 x 2752 | dashboard, Nexa, put-away, inventory |

All names, products, vehicles and quantities in them are made up.

## App Privacy answers
Tracking: **No**. Everything below is **linked to the user** and used for **App Functionality** only.

| Data type | Answer | Why |
|---|---|---|
| Name, Email Address | Yes | Account |
| User ID | Yes | Account, record of who did what |
| Other User Content | Yes | Warehouse entries, uploaded files, questions to Nexa |
| Product Interaction | Yes | Work reports per person, Nexa usage |
| Precise Location | Not kept | Compared once at sign-in, then discarded. Declaring it is the cautious choice. |
| Photos or Videos | Only if production uses Claude | On our own servers a photo is read and discarded |
| Audio Data | No | Turned into text by the phone's speech service |

## Notes for the reviewer (paste into App Review Information)

> Godrej WMS is a business app for warehouse staff. Accounts are created by the organisation's administrator, so there is no sign-up in the app.
>
> Test account: [EMAIL] / [PASSWORD]. It uses a demonstration warehouse with sample data.
>
> Location: asked once at sign-in, only to confirm that floor staff are at their warehouse. The check is off for the test account, so you can choose Don't Allow.
> Camera: scans location barcodes and QR codes, and takes photos of loading sheets for the assistant.
> Microphone and speech: optional voice questions to the assistant.
>
> AI: if the server uses an outside AI company, the app names it and asks for permission before anything is sent. Permission can be withdrawn on the Account screen, which also links to the privacy policy.
>
> To try the assistant, tap the round button in the middle of the bottom bar and ask: Show stock by brand as a bar chart.

**If Apple says the app is for one company only (Guideline 3.2):** ask for unlisted distribution, or publish it as a custom app through Apple Business Manager.
