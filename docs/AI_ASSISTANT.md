# AI assistant (web + mobile)

Ask a question in English, Hindi, Marathi or Hinglish; the assistant picks one existing report, runs it as the
signed-in user, and summarises the result. It never writes SQL and has no write access.

## Who can ask what
Every signed-in user can open it. `AiTargetCatalog` lists each target with the permission(s) that unlock it
(any one is enough). The model is only shown the targets the caller's permissions allow, and the handler
re-checks its choice against that list before anything runs. A question outside the caller's role comes back as a
declined answer written by our code, not the model. Warehouse scoping still applies through the normal query filters.

## Providers (`Ai:Provider`)
- `Ollama` (default): local model, nothing leaves the server, no key. AI Chat runs on `Ai:OllamaChatModel` (default
  `qwen2.5:7b`, install with `ollama pull qwen2.5:7b`) through the same tools, permissions and Confirm step as Claude.
  Photos are read by `Ai:OllamaVisionModel` (default `qwen2.5vl:7b`, `ollama pull qwen2.5vl:7b`; empty = off). See "Local model" below.
- `Claude`: hosted. Routing uses `Ai:ClaudeRouteModel` (default `claude-sonnet-5-5`), the summary uses
  `Ai:ClaudeSummaryModel` (default `claude-haiku-5-5`). Set the key in the `ANTHROPIC_API_KEY` environment
  variable (never commit it).

## Cost controls
- Identical questions from the same permission set reuse the earlier routing for `Ai:PlanCacheMinutes` (15) - no API call.
- The summary model only sees counts and column totals by default; `Ai:SendRowsToProvider=true` also sends up to
  `Ai:MaxRowsToProvider` rows.
- API: `Ai:DailyQuestionLimitPerUser` (default 100) per user per day.
- The stable prompt is marked for prompt caching.

## Comparing models
`tools/ai-eval` holds a role-aware test set (English/Hindi/Marathi/Hinglish, refusal and prompt-injection cases) and a
runner for Claude and OpenAI models. Keys come from `ANTHROPIC_API_KEY` / `OPENAI_API_KEY`; see `run_eval.py`.

## AI Chat (web `/assistant`, mobile "Ask assistant")
A multi-turn chat on top of the same permission-filtered targets. The model gets four tools
(`run_report`, `show_table`, `show_chart`, `export_file`); each runs in-process as the signed-in user and re-checks
permissions itself (`export_file` also needs `Reports.Export`). Results can be shown as tables, bar/pie charts, or
exported to .xlsx/.csv (kept in memory for 15 minutes, only the requesting user can fetch them). Text drafts
(handover notes, emails) are written by the model from rows it fetched.

- Works with `Claude`, `OpenAI` or `Ollama`. With Ollama, rows stay on the server.
- With a hosted provider, rows (first 40 per result) are sent to the model so it can answer; the full result stays on the server
  for tables, charts and exports.
- Cost: one stronger-model call per tool round (max `Ai:ChatMaxToolRounds` = 6), the conversation is prompt-cached
  across rounds, history is trimmed to the last 12 messages, and `Ai:DailyChatLimitPerUser` (60) caps each user.
- Coverage grows by adding targets in `AiTargetCatalog` / `AnalyticsToolCatalog` (each tied to a permission).

## Usage, cost and the action log (Platform Admin only)
Every chat message records its tokens and an estimated cost (`AiUsageLogs`); every preview, confirm and cancel is recorded (`AiActionLogs`).
Platform Admin > "Ask Nexa Usage & Cost" shows cost by day, model and user, the monthly budget and the latest actions. The queries and the budget
command are `[RequiresRole(Platform Admin)]` in the application layer (a Superadmin holding every permission is refused - see `AiTelemetryTests`), the
page is role-locked, and there is deliberately **no API endpoint** for any of it, so no client user and no mobile app can reach it.
`OrganizationSettings.AiMonthlyBudgetUsd`: when this month's estimated cost reaches it, Ask Nexa pauses for the organization until next month.
Prices come from `AiPricing` (override with `Ai:Prices:<model>:Input/Output`, USD per million tokens).

## Scheduled reports and alerts
"Send me pending pullouts every weekday at 8" creates a scheduled report (plan step `schedule_report`, confirmed like any change). A background job
(`AiScheduledReportService`) runs due reports every minute **as that user** (their roles, permissions and warehouse scope), keeps the result (first 200 rows),
and sends a notification; results are on the Scheduled reports page. They call no AI model, so they cost nothing. Time zone: `Ai:ScheduleTimeZone`
(default Asia/Kolkata). The same job sends two alerts to supervisors, at most once a day each: put-aways / pullouts waiting more than
`Ai:AlertPutawayHours` / `Ai:AlertPulloutHours` (default 4; 0 = off). Nothing runs unless Ask Nexa is switched on for the organization.

## Proof that a preview saves nothing
`AiDryRunOnMySqlTests` runs the real preview/commit against a scratch MySQL database: set `GODREJWMS_TEST_MYSQL` to a connection string for a throwaway database
(it is migrated and written to) and run `dotnet test --filter AiDryRunOnMySqlTests`. Without the variable it is skipped.

## Permission in the mobile app
`GET /api/assistant/provider` names the outside company chat data goes to (`AiOptions.OutsideCompany`), or null when the AI runs on our server. For an outside
company the app asks each user first and mounts no chat until they allow it (`mobile/src/chat/aiConsent.ts`); a different company later means asking again. Add a new
hosted provider to `OutsideCompany` too, or users will not be asked. The web app does not ask.

## Local model (`Ai:Provider = Ollama`)
The weights are not fine-tuned. `LocalModelTasks` teaches the model the portal's tasks at run time and checks what it does:
- **Guide per task.** Only the fields and rules of the change being asked for are added to the user's message. Every step in `AiPlanSteps.All`
  must have an entry there (`EveryPlanStep_HasAGuide` fails otherwise). When the wording matches no entry, the model names the kind of change from
  the user's own allowed list.
- **Form first.** For a change the model fills in a JSON form from the user's words; the server only accepts that shape.
- **Nothing invented.** Which record, how much, where to, when and why must be in the conversation; codes may come from fetched data. Otherwise
  the chat asks. Permissions, preview and Confirm are unchanged and still enforced by the toolbox.
- **Answers are checked.** Codes and figures (100 and above) that are not in the data are rejected; the portal's own totals and table are shown instead.
- **Charts and reports.** `LocalReports` handles charts, "report by X", performance of a person and "show this as ..." in code: it runs the report, draws the
  chart and writes the text from the drawn points. The last report request (never data) is remembered for an hour so a follow-up keeps its subject, and is run
  again with the user's own permissions. Usual columns per report are in `Shapes`.
- **Photos.** The vision model only writes out the text it sees; `LocalPhotos` finds the rows. The rows, with numbers missing from the Material Master
  marked, are always shown to the user first, and a change is prepared only on their next message. Text in a picture can fill an inward, an outward order or a
  new material, never name a record to reject, confirm or move. On a 16 GB machine the two models take turns in memory, so the message after a photo is slower.
- **Test set.** `tools/ai-eval/ChatTasks` (photos: `make_photos.py`, `photos.json`): `python3 make_cases.py`, then `dotnet run -- blind.json results.json`. Real tool list, canned data, nothing saved.
  Add new wording that failed in real use to `make_cases.py` before changing a rule.
