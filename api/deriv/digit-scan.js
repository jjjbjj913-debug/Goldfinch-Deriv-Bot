const WS_URL = "wss://api.derivws.com/trading/v1/options/ws/public";
const CANDIDATES = ["R_10","R_25","R_50","R_75","R_100","1HZ10V","1HZ25V","1HZ50V","1HZ75V","1HZ100V"];
const TYPES = ["DIGITEVEN","DIGITODD"];

function isDigitContract(item, type) {
  return item && item.contract_type === type;
}

function scan() {
  return new Promise((resolve) => {
    const ws = new WebSocket(WS_URL);
    const results = new Map(CANDIDATES.map(symbol => [symbol, {
      symbol, contracts_checked: false, even_available: false, odd_available: false,
      quotes: {}, errors: []
    }]));
    const contractRequests = new Map();
    const proposalRequests = new Map();
    let opened = false, done = false, proposalsSent = false;
    let nextId = 96000;

    const finish = (reason) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      try { ws.close(1000, "scan complete"); } catch {}
      const rows = [...results.values()].map(row => {
        const q = Object.values(row.quotes);
        const valid = q.filter(x => x.available);
        const best = valid.sort((a,b) => b.net_return_pct - a.net_return_pct)[0] || null;
        return { ...row, best_quote: best };
      });
      resolve({
        ok: reason === "SCAN_COMPLETE",
        mode: "READ_ONLY_PUBLIC_MARKET_SCAN",
        stake: 1, currency: "USD", duration: 1, duration_unit: "t",
        reason, scanned: rows.length,
        eligible: rows.filter(x => x.even_available || x.odd_available).length,
        markets: rows, scanned_at: Date.now(),
        warning: "Quote availability is not a profitability signal. No trades are placed."
      });
    };

    const timer = setTimeout(() => finish(opened ? "SCAN_TIMEOUT" : "PUBLIC_WS_HANDSHAKE_TIMEOUT"), 22000);

    ws.addEventListener("open", () => {
      opened = true;
      for (const symbol of CANDIDATES) {
        const req_id = ++nextId;
        contractRequests.set(req_id, symbol);
        ws.send(JSON.stringify({ contracts_for: symbol, req_id }));
      }
    });

    ws.addEventListener("message", event => {
      let msg;
      try { msg = JSON.parse(event.data); } catch { return; }
      const id = Number(msg?.req_id);
      if (contractRequests.has(id)) {
        const symbol = contractRequests.get(id);
        const row = results.get(symbol);
        row.contracts_checked = true;
        if (msg.error) {
          row.errors.push({ stage: "contracts_for", code: msg.error.code, message: msg.error.message });
          contractRequests.delete(id);
        } else {
          const available = msg?.contracts_for?.available || [];
          for (const type of TYPES) {
            const found = available.some(item => isDigitContract(item, type));
            row[type === "DIGITEVEN" ? "even_available" : "odd_available"] = found;
            if (found) {
              const req_id = ++nextId;
              proposalRequests.set(req_id, { symbol, type });
              ws.send(JSON.stringify({
                proposal: 1, amount: 1, basis: "stake", contract_type: type,
                currency: "USD", duration: 1, duration_unit: "t",
                underlying_symbol: symbol, req_id
              }));
            }
          }
          contractRequests.delete(id);
        }
        if (!contractRequests.size && !proposalsSent) {
          proposalsSent = true;
          if (!proposalRequests.size) finish("SCAN_COMPLETE");
        }
      } else if (proposalRequests.has(id)) {
        const { symbol, type } = proposalRequests.get(id);
        const row = results.get(symbol);
        const key = type === "DIGITEVEN" ? "EVEN" : "ODD";
        if (msg.error) {
          row.quotes[key] = { available: false, error: msg.error.code, message: msg.error.message };
        } else {
          const p = msg.proposal || {};
          const ask = Number(p.ask_price);
          const payout = Number(p.payout);
          const profit = payout - ask;
          row.quotes[key] = {
            available: typeof p.id === "string" && ask > 0 && payout > ask,
            proposal_id_received: typeof p.id === "string",
            ask_price: Number.isFinite(ask) ? ask : null,
            payout: Number.isFinite(payout) ? payout : null,
            net_profit: Number.isFinite(profit) ? Number(profit.toFixed(4)) : null,
            net_return_pct: ask > 0 && Number.isFinite(profit) ? Number((profit / ask) * 100) : null,
            break_even_win_rate_pct: payout > 0 ? Number((ask / payout * 100).toFixed(2)) : null,
            spot: p.spot ?? null,
            spot_time: p.spot_time ?? null
          };
        }
        proposalRequests.delete(id);
        if (proposalsSent && proposalRequests.size === 0) finish("SCAN_COMPLETE");
      }
    });

    ws.addEventListener("error", () => finish(opened ? "PUBLIC_WS_ERROR" : "PUBLIC_WS_HANDSHAKE_ERROR"));
    ws.addEventListener("close", event => {
      if (!done) finish("PUBLIC_WS_CLOSED_" + String(event.code || "UNKNOWN"));
    });
  });
}

export default async function handler(req, res) {
  if (req.method !== "GET") {
    res.setHeader("Allow", "GET");
    return res.status(405).json({ ok: false, reason: "METHOD_NOT_ALLOWED" });
  }
  res.setHeader("Cache-Control", "no-store, max-age=0");
  try {
    const result = await scan();
    return res.status(result.ok ? 200 : 503).json(result);
  } catch (error) {
    return res.status(503).json({
      ok: false, reason: "DIGIT_SCAN_FAILED",
      error: String(error?.message || "unknown")
    });
  }
}
