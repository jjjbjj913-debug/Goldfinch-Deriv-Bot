# Goldfinch cTrader migration

## Current status

This branch adds the initial cTrader cloud build pipeline without changing the existing Deriv Options production deployment.

The first cBot is an integration shell, not a trading strategy. It is XAUUSD-only, refuses live accounts, and submits no orders. This is intentional: the existing rolling-v8 module was written for timed Deriv CALL/PUT contracts. Its signal-selection logic must be ported and validated for cTrader CFD positions, with price-based SL/TP and durable loss tracking, before execution is enabled.

## Build

GitHub Actions workflow: Build Goldfinch cTrader Algo.

Run it manually from Actions or push changes to this branch. A successful build publishes a GoldfinchXAUUSD-algo artifact containing the .algo file.

## Cloud constraints

cTrader cloud cBots can run independently of the phone. However, cTrader documents that HTTP requests are not sent in cloud execution; WebSocket is restricted to port 25345 on production cloud servers. Therefore the existing Telegram/Vercel/Cloudflare control channel cannot simply be called over ordinary HTTPS from a cloud cBot. A supported relay design must be validated before promising remote Telegram start/stop or live telemetry.

Do not enable trading or upload this scaffold as a live strategy.
