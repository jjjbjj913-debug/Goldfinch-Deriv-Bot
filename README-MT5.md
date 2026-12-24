# Goldfinch MT5 (fresh Android app)

This is a separate Android application project on the `MT5` branch.

## Current starter scope
- Native Android app shell.
- MT5 login ID, password and server input.
- Credentials encrypted locally with Android Keystore (AES/GCM); no credential is sent to GitHub.
- Embedded WebView opens Deriv Trader's Hub over HTTPS.
- GitHub Actions workflow builds a debug APK and uploads it as an artifact.

## Important current limitation
The starter does **not** yet automatically sign in to the MT5 web terminal or place trades. Deriv's documented web flow first opens Trader's Hub, then the user selects an MT5 account and opens MetaTrader 5 web, where MT5 credentials are entered. The exact terminal launch URL and login form must be verified before adding safe autofill. Trade execution must be tested on a demo account before live use.

## Build
GitHub Actions: Actions → Build MT5 Android APK → Run workflow (or push to branch `MT5`). Download the `Goldfinch-MT5-debug` artifact after a successful run.
