# Goldfinch Engine

Goldfinch is a demo-only Deriv trading worker with a dashboard for session control and telemetry.

## Safety defaults

- Trading mode is locked to `DEMO_ONLY`.
- The session starts in `STOPPED` state.
- No contract is purchased until the dashboard explicitly sends a Start command and the worker confirms a fresh heartbeat.
- Demo stake target: USD 1.
- Intended market: Gold (Deriv `frxXAUUSD` intraday CALL/PUT contracts; five-minute minimum confirmed by `contracts_for`).
- Never commit API tokens, control keys, account credentials, or environment files.

## Current deployment

The dashboard and API are hosted on Vercel; the Cloudflare Durable Object publishes a fresh heartbeat. A signed server-to-server bridge now carries a one-use Deriv demo OTP URL to a Vercel Node WebSocket function. The bridge successfully connected to the authorized demo Options account and read the balance. The read-only market adapter now requests up to 1,000 M1 candles and 51 M15 candles, confirms Gold CALL/PUT intraday contracts, and computes the rolling-v8 opposite-direction signal.

**Execution remains locked:** at the latest check, Deriv rejected all 5–10 minute Gold CALL/PUT proposals because trading was unavailable during the current 21:00–23:59 window. The strategy signal was computed, but its matching proposal was unavailable. The news filter, durable risk enforcement, authenticated buy/contract lifecycle, settlement, and Start/Stop control routes are not yet integrated. `trading_enabled` remains false and the engine remains STOPPED.

## Remaining worker behavior

1. Maintain a continuous heartbeat independent of dashboard requests.
2. Poll the control channel for Start and Stop commands.
3. Publish worker state, balance, open-contract state, and trade counters.
4. Stop opening new positions after a Stop command; allow an active contract to settle.
5. Enforce demo-only execution and risk limits in the worker, not only in the browser.

## Required environment variables

Configure these only in the hosting provider's encrypted environment-variable settings:

- `DERIV_APP_ID`
- `DERIV_PAT` (demo token only)
- `GOLDFINCH_CONTROL_KEY`

Do not put secret values in this repository or in client-side code.

## Verification checklist

- [x] Worker publishes a fresh heartbeat across repeated checks.
- [x] Deriv Options demo account is REST-authorized and balance is readable.
- [x] Gold CALL/PUT intraday contracts and candle history are verified.
- [x] Rolling-v8 signal is computed read-only and shown in the Mini App.
- [x] Signed authenticated Options bridge can read the demo balance (one-shot diagnostic only).
- [ ] Persistent authenticated execution/contract updates are implemented and stable.
- [ ] A valid proposal is available for the selected direction and duration.
- [ ] News filter, one-open-contract lock, USD 1 stake, 3-loss cooldown, and 4% session drawdown are enforced durably.
- [ ] Proposal → buy → open-contract stream → early-profit exit/settlement is tested end-to-end.
- [ ] Start and Stop controls are tested in demo mode.

**Important:** Until all checks pass, leave trading stopped. A successful build or boot log is not proof that the worker is healthy or that trades can be managed safely.


## Telegram replacement dashboard

The Telegram webhook lives at `/api/telegram/webhook` and supports `/start`, `/help`, `/status`, `/balance`, `/trades`, and `/stop`.

Required encrypted Vercel Production variables:

- `TELEGRAM_BOT_TOKEN`
- `TELEGRAM_OWNER_ID` (numeric Telegram user ID; initially discoverable from the bot's setup reply)
- `TELEGRAM_WEBHOOK_SECRET` (Telegram webhook secret header value)

The current handler is intentionally a safe control shell: it does not place trades or claim to control the engine. A persistent authenticated control/status channel and the execution lifecycle must be implemented and verified before enabling trading.

To register the webhook after deployment, call Telegram's `setWebhook` Bot API from a private browser/session using the bot token and the deployed HTTPS URL ending in `/api/telegram/webhook`. Do not put the bot token in GitHub, source code, or chat.
