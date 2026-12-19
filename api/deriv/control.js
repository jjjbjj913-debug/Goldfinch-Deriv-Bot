import { createHmac, timingSafeEqual } from "node:crypto";

const json = (res, status, body) => res.status(status).setHeader("Cache-Control", "no-store").json(body);
const WORKER = "https://goldfinch-engine-worker.kipkiruibrian102198.workers.dev";

function safeEqualHex(a, b) {
  if (typeof a !== "string" || !/^[a-f0-9]{64}$/i.test(a) ||
      typeof b !== "string" || !/^[a-f0-9]{64}$/i.test(b)) return false;
  const x = Buffer.from(a, "hex"), y = Buffer.from(b, "hex");
  return x.length === y.length && timingSafeEqual(x, y);
}

function verifyTelegramInitData(initData, botToken) {
  if (typeof initData !== "string" || initData.length > 8192 || !botToken) return null;
  const params = new URLSearchParams(initData);
  const supplied = params.get("hash");
  const authDate = Number(params.get("auth_date"));
  if (!supplied || !Number.isSafeInteger(authDate) ||
      Math.abs(Date.now() / 1000 - authDate) > 3600) return null;
  const entries = [...params.entries()].filter(([key]) => key !== "hash")
    .sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0);
  const check = entries.map(([key, value]) => key + "=" + value).join("\n");
  const secret = createHmac("sha256", botToken).update("WebAppData").digest();
  const expected = createHmac("sha256", secret).update(check).digest("hex");
  if (!safeEqualHex(expected, supplied)) return null;
  let user;
  try { user = JSON.parse(params.get("user") || "null"); } catch { return null; }
  if (!user || !Number.isSafeInteger(Number(user.id))) return null;
  return { id: String(user.id), authDate };
}

function sign(secret, stamp, raw) {
  return createHmac("sha256", secret).update(stamp + "." + raw).digest("hex");
}

export default async function handler(req, res) {
  if (req.method !== "POST") {
    res.setHeader("Allow", "POST");
    return json(res, 405, { ok: false, reason: "METHOD_NOT_ALLOWED" });
  }
  const body = req.body && typeof req.body === "object" ? req.body : null;
  if (!body || !["status", "start", "stop"].includes(body.action) ||
      typeof body.initData !== "string") {
    return json(res, 400, { ok: false, reason: "INVALID_REQUEST" });
  }
  const user = verifyTelegramInitData(body.initData, process.env.TELEGRAM_BOT_TOKEN);
  if (!user) return json(res, 401, { ok: false, reason: "TELEGRAM_AUTH_REJECTED" });

  const secret = process.env.GOLDFINCH_CONTROL_KEY;
  if (!secret) return json(res, 503, { ok: false, reason: "CONTROL_SECRET_NOT_CONFIGURED" });

  const command = { action: body.action, telegram_user_id: user.id };
  if (body.action === "start") {
    const { market, stake, takeProfit, stopLoss, maxLossStreak } = body.config || {};
    if (typeof market !== "string" || !/^(R_(10|25|50|75|100)|1HZ(10|25|50|75|100)V)$/.test(market) ||
        !Number.isFinite(stake) || stake < 0.35 || stake > 5 ||
        !Number.isFinite(takeProfit) || takeProfit <= 0 || takeProfit > 100 ||
        !Number.isFinite(stopLoss) || stopLoss <= 0 || stopLoss > 100 ||
        maxLossStreak !== 3) {
      return json(res, 400, { ok: false, reason: "INVALID_DEMO_RISK_CONFIG" });
    }
    command.config = { market, stake, takeProfit, stopLoss, maxLossStreak: 3, currency: "USD", accountType: "demo" };
  }
  const raw = JSON.stringify(command);
  const stamp = String(Date.now());
  let upstream;
  try {
    upstream = await fetch(WORKER + "/control", {
      method: "POST",
      headers: {
        "content-type": "application/json",
        "x-goldfinch-timestamp": stamp,
        "x-goldfinch-signature": sign(secret, stamp, raw)
      },
      body: raw,
      signal: AbortSignal.timeout(10000)
    });
  } catch {
    return json(res, 502, { ok: false, reason: "ENGINE_UNREACHABLE" });
  }
  let result;
  try { result = await upstream.json(); } catch { result = { ok: false, reason: "ENGINE_INVALID_RESPONSE" }; }
  return json(res, upstream.status, { ...result, authenticated: true, mode: "DEMO_ONLY" });
}
