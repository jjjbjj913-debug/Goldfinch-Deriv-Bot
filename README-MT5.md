# Goldfinch MT5

Separate Android app on the `MT5` branch.

## Version 1.0.3 — protocol discovery
- Keeps the Deriv-Demo login flow and Android Keystore credential encryption.
- Adds a WebView discovery monitor that inventories visible terminal controls, canvases, frames and relevant resource URLs.
- Observes WebSocket connections created after the monitor is installed, recording connection state and metadata only. Message bodies and credentials are not logged.
- Repeats terminal snapshots every 12 seconds.

## Important limitations
This is a transport-discovery build, **not an automatic trader**. The monitor is installed after the page load, so it may miss an already-open WebSocket. It cannot read chart data drawn only to canvas or inspect cross-origin frame internals. No MT5-specific protocol, market-data subscription, order request, stop-loss placement, or position-close command has yet been verified. The Pocket Option socket protocol is not compatible with MT5.

Trading remains disabled. Do not use a real account. The next step is to inspect the discovery report on the Deriv-Demo terminal and identify a supported MT5 data and order interface before implementing execution.

## Build
GitHub Actions → Build MT5 Android APK. Pushes to `MT5` trigger a debug build and upload the `Goldfinch-MT5-debug` artifact.
