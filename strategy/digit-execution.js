import { markOpen, reserveEntry, settle, stopSession } from "./demo-risk.js";

const API = "https://api.derivws.com";
const json = (x) => JSON.stringify(x);

function wsRequest(ws, payload, reqId, timeoutMs = 12000) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      ws.removeEventListener("message", onMessage);
      reject(new Error("DERIV_REQUEST_TIMEOUT"));
    }, timeoutMs);
    const onMessage = (event) => {
      let message;
      try { message = JSON.parse(event.data); } catch { return; }
      if (Number(message.req_id) !== reqId) return;
      clearTimeout(timer);
      ws.removeEventListener("message", onMessage);
      if (message.error) reject(new Error(message.error.code || "DERIV_REQUEST_REJECTED"));
      else resolve(message);
    };
    ws.addEventListener("message", onMessage);
    ws.send(JSON.stringify({ ...payload, req_id: reqId }));
  });
}

async function openDemoSocket(env, accountId) {
  if (!env.DERIV_PAT || !env.DERIV_APP_ID) throw new Error("DERIV_CREDENTIALS_NOT_CONFIGURED");
  const response = await fetch(API + "/trading/v1/options/accounts/" + encodeURIComponent(accountId) + "/otp", {
    method: "POST",
    headers: {
      Authorization: "Bearer " + env.DERIV_PAT,
      "Deriv-App-ID": String(env.DERIV_APP_ID),
      Accept: "application/json"
    },
    signal: AbortSignal.timeout(12000)
  });
  if (!response.ok) throw new Error("DERIV_OTP_HTTP_" + response.status);
  const body = await response.json();
  const url = body?.data?.url;
  if (typeof url !== "string" ||
      !url.startsWith("wss://api.derivws.com/trading/v1/options/ws/demo?")) {
    throw new Error("DEMO_OTP_URL_REQUIRED");
  }
  const ws = new WebSocket(url);
  await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("DERIV_WS_OPEN_TIMEOUT")), 12000);
    ws.addEventListener("open", () => { clearTimeout(timer); resolve(); }, { once: true });
    ws.addEventListener("error", () => { clearTimeout(timer); reject(new Error("DERIV_WS_OPEN_FAILED")); }, { once: true });
  });
  return ws;
}

/**
 * Opens exactly one Digit Even/Odd demo contract and waits for settlement.
 * onBought must durably persist the contract ID before settlement tracking begins.
 * BUY_RESULT_UNCERTAIN means the caller must reconcile statement before another buy.
 */
export async function executeDigitEvenOdd({
  env, accountId, market, stake, side, onBought, settlementTimeoutMs = 90000
}) {
  if (!accountId || !/^(R_(10|25|50|75|100)|1HZ(10|25|50|75|100)V)$/.test(market || "") ||
      !Number.isFinite(stake) || stake < 0.35 || stake > 5 ||
      !["EVEN", "ODD"].includes(side)) throw new Error("INVALID_DEMO_TRADE_CONFIG");

  const ws = await openDemoSocket(env, accountId);
  try {
    const proposalResponse = await wsRequest(ws, {
      proposal: 1, amount: stake, basis: "stake",
      contract_type: side === "EVEN" ? "DIGITEVEN" : "DIGITODD",
      currency: "USD", duration: 1, duration_unit: "t",
      underlying_symbol: market
    }, 81001);
    const proposal = proposalResponse.proposal;
    if (!proposal?.id || !Number.isFinite(Number(proposal.ask_price)) ||
        Number(proposal.ask_price) <= 0) throw new Error("INVALID_DIGIT_PROPOSAL");

    let bought;
    try {
      bought = await wsRequest(ws, {
        buy: proposal.id, price: Number(proposal.ask_price)
      }, 81002, 15000);
    } catch (error) {
      if (error.message === "DERIV_REQUEST_TIMEOUT") throw new Error("BUY_RESULT_UNCERTAIN");
      throw error;
    }
    const contractId = bought?.buy?.contract_id;
    if (!contractId) throw new Error("BUY_RESULT_UNCERTAIN");
    try { await onBought({
      contractId, proposalId: proposal.id, side, stake,
      buyPrice: Number(bought.buy.buy_price), transactionId: bought.buy.transaction_id
    }); } catch { throw new Error("OPEN_CONTRACT_PERSIST_FAILED"); }

    const reqId = 81003;
    const finalContract = await new Promise((resolve, reject) => {
      let finished = false;
      const finish = (error, value) => {
        if (finished) return;
        finished = true;
        clearTimeout(timer);
        ws.removeEventListener("message", onMessage);
        if (error) reject(error); else resolve(value);
      };
      const timer = setTimeout(() => finish(new Error("SETTLEMENT_TIMEOUT")), settlementTimeoutMs);
      const onMessage = (event) => {
        let message;
        try { message = JSON.parse(event.data); } catch { return; }
        if (Number(message.req_id) !== reqId) return;
        if (message.error) return finish(new Error(message.error.code || "SETTLEMENT_STREAM_ERROR"));
        const contract = message.proposal_open_contract;
        if (!contract || String(contract.contract_id) !== String(contractId)) return;
        if (contract.is_sold || contract.is_expired) finish(null, contract);
      };
      ws.addEventListener("message", onMessage);
      ws.send(JSON.stringify({
        proposal_open_contract: 1, contract_id: contractId, subscribe: 1, req_id: reqId
      }));
    });

    const profit = Number(finalContract.profit);
    if (!Number.isFinite(profit)) throw new Error("SETTLEMENT_PROFIT_MISSING");
    return {
      contractId, proposalId: proposal.id, side, stake, profit,
      status: finalContract.status || (profit >= 0 ? "won" : "lost"),
      entrySpot: finalContract.entry_tick ?? null,
      exitSpot: finalContract.exit_tick ?? null,
      settledAt: Date.now()
    };
  } finally {
    try { ws.close(1000, "Goldfinch demo contract cycle complete"); } catch {}
  }
}

export async function recordDigitSettlement(storage, session, contractId, result) {
  const latest = await storage.get("session") || session;
  const next = settle(latest, contractId, result.profit);
  const ledger = await storage.get("trade_ledger") || [];
  ledger.push({
    contractId: String(contractId), side: result.side, stake: result.stake,
    profit: result.profit, pnlAfter: next.pnl, consecutiveLosses: next.losses,
    status: result.status, settledAt: result.settledAt
  });
  await storage.put("trade_ledger", ledger.slice(-500));
  await storage.put("session", next);
  return next;
}

export async function runDemoDigitStep({ storage, env, accountId, session }) {
  if (!session?.running || session.open) throw new Error("ENTRY_BLOCKED");
  const side = session.nextSide === "ODD" ? "ODD" : "EVEN";
  const orderId = crypto.randomUUID();
  let pending = reserveEntry(session, orderId);
  pending = { ...pending, nextSide: side === "EVEN" ? "ODD" : "EVEN" };
  await storage.put("session", pending);

  try {
    const result = await executeDigitEvenOdd({
      env, accountId, market: session.market, stake: session.stake, side,
      onBought: async (trade) => {
        pending = markOpen(pending, orderId, trade.contractId);
        pending = { ...pending, open: { ...pending.open, side, stake: session.stake,
          proposalId: trade.proposalId, buyPrice: trade.buyPrice } };
        await storage.put("session", pending);
      }
    });
    const next = await recordDigitSettlement(storage, pending, result.contractId, result);
    if (next.running) await storage.put("session", { ...next, lastTrade: result });
    return { session: next, result };
  } catch (error) {
    if (error.message === "BUY_RESULT_UNCERTAIN" || error.message === "SETTLEMENT_TIMEOUT" ||
        error.message === "SETTLEMENT_STREAM_ERROR" || error.message === "OPEN_CONTRACT_PERSIST_FAILED") {
      const locked = stopSession(pending, error.message);
      await storage.put("session", { ...locked, executionError: error.message });
      throw error;
    }
    const recovered = { ...pending, open: null, lastExecutionError: error.message };
    await storage.put("session", recovered);
    throw error;
  }
}
