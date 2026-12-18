# Goldfinch strategy port — demo-only

## Source and parity

The reference implementation is `XAU_ScanScalper_v8_0_OppositeDirection.mq5` in the repository root on `main`.

- `rolling-v8.js` ports the rolling scanner: 500-bar window plus current candle, moving-average/momentum rule sweep, trend/reversal modes, ATR regime and stop logic, fit/validation split, blind-test survivor filter, weighted vote, and higher-timeframe filter.
- `deriv-options.js` contains Deriv Options request builders and fail-closed entry/risk guards. It does not open a WebSocket or place an order.
- `rolling-v8.test.js` contains deterministic regression checks for the scanner direction, proposal mapping, one-contract guard, demo-only guard, session drawdown and loss cooldown.

## Deriv mapping

The EA deliberately executes the opposite of the scanner result:

| Scanner result | Deriv contract |
|---|---|
| BUY | PUT |
| SELL | CALL |

The selected MQL5 horizon is measured in M1 bars, so it maps to a minute-duration contract. Gold Options commonly have a five-minute minimum; the port therefore excludes horizons below five minutes. The exact symbol, CALL/PUT availability, and offered duration must still be confirmed from Deriv `active_symbols` and `contracts_for` before an entry is permitted.

## User-approved demo limits

These are fixed in `EXECUTION_LIMITS`, not exposed as strategy inputs:

- Options demo account only; USD only.
- USD 1 stake per contract.
- At most one open contract.
- Three consecutive losses trigger a 30-minute pause.
- Stop new entries once session drawdown reaches 4%.
- Real-account execution disabled.
- Engine defaults to disabled/stopped.

## Important product differences / remaining work

This is not a line-for-line execution port. MT5 positions and Deriv fixed-risk Options contracts have different lifecycles.

1. MT5 lots, margin calculation, spread points, broker SL/TP, and ATR trailing stops do not transfer directly to a fixed-stake Rise/Fall contract. The Deriv stake caps the maximum loss at USD 1 per contract; the contract's expiry is the hard settlement boundary.
2. The EA's quick-profit exit can map to a Deriv early sell only when the contract reports `is_valid_to_sell` and positive profit. The adapter only builds that request; a live contract stream and settlement handler still need to be integrated.
3. The MQL5 high-impact USD news block uses the terminal economic calendar. A verified news-calendar source has not yet been connected. Until it is, `newsFilterReady` must remain false and the entry guard must block all trades.
4. The 4% drawdown guard needs a durable session-start balance, updated balance/equity data, and settlement accounting. It must not be inferred from a stale cached health snapshot.
5. The source's weekly drawdown and server-hour session controls need explicit Deriv-side equivalents if retained.
6. The current Cloudflare Worker is still a diagnostic health/balance probe. These modules have been committed to the repository but are not yet imported by the deployed Worker.

## Deployment gate

Do not enable the Start control or set `tradingEnabled=true` until all of the following are verified end-to-end on the demo account:

- Correct Gold underlying symbol and supported CALL/PUT contract durations.
- Authenticated, persistent Options WebSocket and current balance.
- Candle history and M15 higher-timeframe history are fresh and complete.
- Strategy parity fixtures and live signal sanity checks pass.
- News filter is operational (or the user explicitly accepts a documented alternative).
- Proposal → buy → open-contract stream → early-profit exit/expiry settlement works.
- One-open-contract lock, USD 1 stake, 3-loss/30-minute cooldown, and 4% session drawdown are durable and tested.
- Real account IDs are rejected by the worker, regardless of UI state.

The strategy has not been performance-validated or shown to be profitable. No live or demo orders are placed by these files.
