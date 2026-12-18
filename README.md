# Goldfinch Engine

Goldfinch is a demo-only Deriv trading worker with a dashboard for session control and telemetry.

## Safety defaults

- Trading mode is locked to `DEMO_ONLY`.
- The session starts in `STOPPED` state.
- No contract is purchased until the dashboard explicitly sends a Start command and the worker confirms a fresh heartbeat.
- Demo stake target: USD 1.
- Intended market: Gold (XAUUSD / Deriv symbol mapping must be verified against the live demo account before use).
- Never commit API tokens, control keys, account credentials, or environment files.

## Current deployment

The dashboard and API are hosted on Vercel. The worker process boots in the existing deployment, but its heartbeat has not been reliably sustained. A stable worker heartbeat and a verified Deriv demo connection are required before enabling session controls.

## Planned worker behavior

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

- [ ] Worker stays alive and publishes heartbeat continuously.
- [ ] Health endpoint reports a fresh heartbeat across multiple checks.
- [ ] Worker authenticates to the intended Deriv demo account.
- [ ] Balance and contract updates are received.
- [ ] Start and Stop controls are tested with demo mode and USD 1 stake.
- [ ] Stop behavior and loss/drawdown guards are verified.

**Important:** Until all checks pass, leave trading stopped. A successful build or boot log is not proof that the worker is healthy or that trades can be managed safely.


## Telegram replacement dashboard

The Telegram webhook lives at `/api/telegram/webhook` and supports `/start`, `/help`, `/status`, `/balance`, `/trades`, and `/stop`.

Required encrypted Vercel Production variables:

- `TELEGRAM_BOT_TOKEN`
- `TELEGRAM_OWNER_ID` (numeric Telegram user ID; initially discoverable from the bot's setup reply)
- `TELEGRAM_WEBHOOK_SECRET` (Telegram webhook secret header value)

The current handler is intentionally a safe control shell: status reports `NO_HEARTBEAT`, Start is locked, and Stop reports the session is already stopped. It does not place trades or claim to control a worker. A persistent worker and its authenticated control/status channel must be implemented and verified before enabling trading.

To register the webhook after deployment, call Telegram's `setWebhook` Bot API from a private browser/session using the bot token and the deployed HTTPS URL ending in `/api/telegram/webhook`. Do not put the bot token in GitHub, source code, or chat.
