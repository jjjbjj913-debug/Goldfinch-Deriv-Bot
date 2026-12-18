import { scanRollingV8 } from "../../strategy/rolling-v8.js";

const WS_URL = "wss://api.derivws.com/trading/v1/options/ws/public";
const GOLD = "frxXAUUSD";
let cache = { at: 0, data: null };

function fetchMarket() {
  return new Promise((resolve) => {
    const ids = { symbols: 73001, contracts: 73002, m1: 73003, m15: 73004 };
    const proposalIds = {};
    const got = {};
    let opened = false;
    let done = false;

    for (const type of ["CALL", "PUT"]) {
      for (let duration = 5; duration <= 10; duration++) {
        proposalIds[type + "_" + duration] = {
          type, duration, req_id: 73100 + Object.keys(proposalIds).length
        };
      }
    }

    const ws = new WebSocket(WS_URL);
    const timer = setTimeout(
      () => finish(opened ? "PUBLIC_WS_DATA_TIMEOUT" : "PUBLIC_WS_HANDSHAKE_TIMEOUT"),
      18000
    );

    const finish = (reason) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      try { ws.close(); } catch {}

      const symbols = Array.isArray(got.symbols?.active_symbols) ? got.symbols.active_symbols : [];
      const available = Array.isArray(got.contracts?.contracts_for?.available)
        ? got.contracts.contracts_for.available
        : Array.isArray(got.contracts?.available) ? got.contracts.available : [];

      const findIntraday = (type) => available.find((x) =>
        x.contract_type === type &&
        x.contract_category === "callput" &&
        x.min_contract_duration === "5m" &&
        x.expiry_type === "intraday"
      );

      const callContract = findIntraday("CALL");
      const putContract = findIntraday("PUT");
      const m1 = Array.isArray(got.m1?.candles) ? got.m1.candles : [];
      const m15 = Array.isArray(got.m15?.candles) ? got.m15.candles : [];
      const cutoff = Math.floor(Date.now() / 900000) * 900;
      const htf = m15
        .filter((c) => Number(c.epoch) < cutoff && Number.isFinite(Number(c.close)))
        .map((c) => Number(c.close));

      const contractsOk = !!callContract && !!putContract;
      const marketOk = opened && contractsOk && m1.length >= 602 && htf.length >= 50;
      let signal = null;
      let why = !opened ? reason :
        !contractsOk ? "GOLD_INTRADAY_CALL_PUT_UNAVAILABLE" :
        m1.length < 602 ? "INSUFFICIENT_M1_CANDLES" :
        htf.length < 50 ? "INSUFFICIENT_CLOSED_M15_CANDLES" : "NO_SIGNAL";

      if (marketOk) {
        try {
          const result = scanRollingV8(
            m1.map((c) => ({
              time: Number(c.epoch), open: Number(c.open),
              high: Number(c.high), low: Number(c.low), close: Number(c.close)
            })),
            { htfCloses: htf.slice(-50), requireHtf: true, minContractDurationMinutes: 5 }
          );
          why = result.ok ? null : result.reason;
          if (result.ok) {
            signal = {
              scanner_direction: result.scannerDirection > 0 ? "BUY" : "SELL",
              execution_direction: result.executionDirection > 0 ? "BUY" : "SELL",
              contract_type: result.executionContract,
              duration_minutes: result.durationMinutes,
              target_atr: result.targetATR,
              vote_share: result.voteShare,
              tested: result.tested,
              timed_out: result.timedOut,
              signal_at: Date.now()
            };
          }
        } catch {
          why = "SCANNER_RUNTIME_ERROR";
        }
      }

      const proposalChecks = {};
      const proposalErrors = {};
      for (const [key, item] of Object.entries(proposalIds)) {
        const message = got[key];
        const proposal = message?.proposal || message;
        proposalChecks[key] = !!(
          proposal && typeof proposal.id === "string" && Number(proposal.ask_price) > 0
        );
        if (message?.error) {
          proposalErrors[key] = {
            code: message.error.code,
            message: message.error.message
          };
        }
      }

      const chosenKey = signal ? signal.contract_type + "_" + signal.duration_minutes : null;
      resolve({
        market_verified: marketOk,
        market_reason: marketOk
          ? "GOLD_INTRADAY_CALL_PUT_5M_TO_1D_AND_CANDLES_VERIFIED"
          : why,
        symbol_listed: symbols.some((x) => x.symbol === GOLD),
        active_symbol_count: symbols.length,
        callput_contracts: {
          call_min: callContract?.min_contract_duration || null,
          call_max: callContract?.max_contract_duration || null,
          put_min: putContract?.min_contract_duration || null,
          put_max: putContract?.max_contract_duration || null
        },
        proposal_checks: proposalChecks,
        proposal_errors: proposalErrors,
        signal,
        proposal_available_for_signal: chosenKey ? proposalChecks[chosenKey] === true : false,
        candles_count: m1.length,
        htf_candles_count: htf.length,
        strategy_reason: why,
        strategy_at: Date.now()
      });
    };

    ws.addEventListener("open", () => {
      opened = true;
      const send = (request) => ws.send(JSON.stringify(request));
      send({ active_symbols: "brief", req_id: ids.symbols });
      send({ contracts_for: GOLD, req_id: ids.contracts });
      send({
        ticks_history: GOLD, count: 1000, end: "latest",
        style: "candles", granularity: 60, req_id: ids.m1
      });
      send({
        ticks_history: GOLD, count: 51, end: "latest",
        style: "candles", granularity: 900, req_id: ids.m15
      });
      for (const item of Object.values(proposalIds)) {
        send({
          proposal: 1, amount: 1, basis: "stake",
          contract_type: item.type, currency: "USD",
          duration: item.duration, duration_unit: "m",
          underlying_symbol: GOLD, req_id: item.req_id
        });
      }
    });

    ws.addEventListener("message", (event) => {
      let message;
      try { message = JSON.parse(event.data); } catch { return; }
      const id = Number(message?.req_id);
      let key = Object.keys(ids).find((name) => ids[name] === id);
      if (!key) {
        key = Object.keys(proposalIds).find((name) => proposalIds[name].req_id === id);
      }
      if (!key) return;
      got[key] = message;
      if (
        Object.keys(ids).every((name) => got[name] !== undefined) &&
        Object.keys(proposalIds).every((name) => got[name] !== undefined)
      ) finish("PUBLIC_WS_DIAGNOSTICS_COMPLETE");
    });

    ws.addEventListener("error", () =>
      finish(opened ? "PUBLIC_WS_ERROR_AFTER_OPEN" : "PUBLIC_WS_HANDSHAKE_ERROR")
    );
    ws.addEventListener("close", (event) => {
      if (!done) finish("PUBLIC_WS_CLOSED_" + String(event.code || "UNKNOWN"));
    });
  });
}

export default async function handler(req, res) {
  if (req.method !== "GET") {
    res.setHeader("Allow", "GET");
    return res.status(405).json({ ok: false, error: "method_not_allowed" });
  }
  res.setHeader("Cache-Control", "no-store, max-age=0");
  if (cache.data && Date.now() - cache.at < 30000) {
    return res.status(200).json(cache.data);
  }
  try {
    const data = await fetchMarket();
    cache = { at: Date.now(), data };
    return res.status(data.market_verified ? 200 : 503).json(data);
  } catch (error) {
    return res.status(503).json({
      market_verified: false,
      market_reason: "MARKET_FETCH_FAILED",
      error: String(error?.message || "unknown")
    });
  }
}
