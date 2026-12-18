import { createHmac, timingSafeEqual } from "node:crypto";

const json = (res, status, body) => res.status(status).setHeader("Cache-Control", "no-store").json(body);

function authorized(req, raw) {
  const secret = process.env.GOLDFINCH_CONTROL_KEY;
  const stamp = req.headers["x-goldfinch-timestamp"];
  const supplied = req.headers["x-goldfinch-signature"];
  if (!secret || typeof stamp !== "string" || typeof supplied !== "string") return false;
  const ts = Number(stamp);
  if (!Number.isSafeInteger(ts) || Math.abs(Date.now() - ts) > 60_000) return false;
  const expected = createHmac("sha256", secret).update(stamp + "." + raw).digest("hex");
  const a = Buffer.from(expected, "hex");
  const b = Buffer.from(supplied, "hex");
  return a.length === b.length && timingSafeEqual(a, b);
}

function readBalance(url) {
  return new Promise((resolve) => {
    let settled = false;
    let opened = false;
    let ws;
    const finish = (result) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      try { ws?.close(1000, "diagnostic complete"); } catch {}
      resolve(result);
    };
    const timer = setTimeout(() => finish({
      ok: false, connected: opened, reason: opened ? "WS_BALANCE_TIMEOUT" : "WS_HANDSHAKE_TIMEOUT"
    }), 12000);
    try {
      ws = new WebSocket(url);
      ws.addEventListener("open", () => {
        opened = true;
        ws.send(JSON.stringify({ balance: 1, req_id: 74101 }));
      });
      ws.addEventListener("message", (event) => {
        let msg;
        try { msg = JSON.parse(event.data); } catch { return; }
        if (msg?.error) return finish({
          ok: false, connected: true, reason: "DERIV_" + String(msg.error.code || "API_ERROR")
        });
        if (msg?.msg_type === "balance" || msg?.balance) {
          const data = msg.balance || msg;
          const balance = Number(data.balance);
          if (Number.isFinite(balance)) finish({
            ok: true, connected: true, balance, currency: data.currency || null,
            loginid: data.loginid || null, reason: "AUTHENTICATED_BALANCE_RECEIVED"
          });
        }
      });
      ws.addEventListener("error", () => finish({
        ok: false, connected: opened, reason: opened ? "WS_ERROR_AFTER_OPEN" : "WS_HANDSHAKE_ERROR"
      }));
      ws.addEventListener("close", (event) => {
        if (!settled) finish({
          ok: false, connected: opened, reason: "WS_CLOSED_" + String(event.code || "UNKNOWN")
        });
      });
    } catch {
      finish({ ok: false, connected: false, reason: "WS_RUNTIME_ERROR" });
    }
  });
}

export default async function handler(req, res) {
  if (req.method !== "POST") {
    res.setHeader("Allow", "POST");
    return json(res, 405, { ok: false, reason: "METHOD_NOT_ALLOWED" });
  }
  const body = req.body && typeof req.body === "object" ? req.body : null;
  if (!body || body.action !== "balance" || typeof body.otp_url !== "string") {
    return json(res, 400, { ok: false, reason: "INVALID_REQUEST" });
  }
  const raw = JSON.stringify(body);
  if (!authorized(req, raw)) return json(res, 401, { ok: false, reason: "SIGNATURE_REJECTED" });
  let parsed;
  try { parsed = new URL(body.otp_url); } catch {
    return json(res, 400, { ok: false, reason: "OTP_URL_INVALID" });
  }
  if (parsed.protocol !== "wss:" || parsed.hostname !== "api.derivws.com" ||
      parsed.pathname !== "/trading/v1/options/ws/demo" || !parsed.search) {
    return json(res, 400, { ok: false, reason: "OTP_URL_REJECTED" });
  }
  const result = await readBalance(parsed.toString());
  return json(res, result.ok ? 200 : 503, result);
}
