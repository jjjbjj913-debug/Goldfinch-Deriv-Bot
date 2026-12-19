# Goldfinch XAUUSD cTrader cBot

## Implementation status

This branch contains a native cTrader C# cBot for XAUUSD CFD demo testing. It does not use Telegram, Vercel, Cloudflare, Deriv, a VPS, or an external signal service.

The CFD implementation is an adaptation of the rolling-v8 research ideas, not a byte-for-byte translation of Deriv CALL/PUT execution. It searches a bounded set of moving-average/momentum rules on rolling historical bars, requires positive fit, validation, and blind-holdout expectancy, requires 60% directional weighted consensus, applies an H1 trend filter and a volatility-regime filter, then uses ATR-based stop-loss and take-profit.

## Safety controls

- Refuses to start on a live account.
- Stops if attached to a symbol other than the exact configured symbol (default XAUUSD).
- Trading is disabled by default. The user must explicitly enable it in the cBot parameters.
- One Goldfinch position maximum.
- Default volume 0.01 lots; broker minimum/volume normalization is checked.
- Initial stop loss 1.5 ATR; default take profit 1.0 ATR.
- Stops the cBot after three consecutive losing positions; a manual restart is required.
- 30-minute default cooldown after a closed trade.
- Stops after a 4% session-equity drawdown.
- Backtest resolves a candle that touches both stop and target as a stop (conservative tie-break).

The three-loss counter and session drawdown baseline are in-memory for the current cBot run. They reset when the instance is restarted. Do not restart after a risk halt without reviewing the demo results.

## Build

GitHub Actions workflow: **Build Goldfinch cTrader Algo**. Run it manually from the Actions tab or push a change to this branch. A successful workflow should publish the `GoldfinchXAUUSD-algo` artifact containing `GoldfinchXAUUSD.algo`.

The project targets .NET 6, matching cTrader Automate's documented runtime, and uses the official `cTrader.Automate` NuGet package.

## Important testing notes

A successful compile proves only that the algo builds. It does not prove profitability or correct behavior on every broker's XAUUSD contract. First run a cTrader backtest and then a demo cloud instance. Check the broker's XAUUSD symbol name, pip size, minimum volume, spread, commission, and execution rules. Do not use a live account.