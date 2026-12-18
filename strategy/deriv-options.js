// Deriv Options execution adapter for the Goldfinch rolling-v8 strategy.
// Request builders only: callers must enforce the durable worker-side gates before sending.
import { EXECUTION_LIMITS } from "./rolling-v8.js";

export function buildProposalRequest(signal, underlyingSymbol, currency = "USD", reqId = 81001) {
  if (!signal?.ok || ![-1, 1].includes(signal.executionDirection)) {
    throw new Error("A validated rolling-v8 signal is required");
  }
  if (!/^[A-Za-z0-9_]{2,30}$/.test(String(underlyingSymbol || ""))) {
    throw new Error("A verified Deriv underlying symbol is required");
  }
  if (currency !== EXECUTION_LIMITS.currency) {
    throw new Error("Goldfinch is locked to the USD demo account");
  }
  const duration = Number(signal.durationMinutes);
  if (!Number.isInteger(duration) || duration < 5 || duration > 10) {
    throw new Error("Signal duration is outside the verified Gold options window");
  }
  return {
    proposal: 1,
    amount: EXECUTION_LIMITS.stake,
    basis: "stake",
    contract_type: signal.executionDirection > 0 ? "CALL" : "PUT",
    currency: EXECUTION_LIMITS.currency,
    duration,
    duration_unit: "m",
    underlying_symbol: underlyingSymbol,
    req_id: reqId
  };
}

export function buildBuyRequest(proposal, reqId = 81002) {
  const id = proposal?.id;
  const askPrice = Number(proposal?.ask_price);
  if (typeof id !== "string" || !id || !(askPrice > 0)) {
    throw new Error("A fresh, valid Deriv proposal is required before buying");
  }
  return { buy: id, price: askPrice, req_id: reqId };
}

export function buildOpenContractSubscription(contractId, reqId = 81003) {
  if (!(Number(contractId) > 0)) throw new Error("Valid contract ID required");
  return { proposal_open_contract: 1, contract_id: Number(contractId), subscribe: 1, req_id: reqId };
}

export function buildEarlyProfitExit(contract) {
  if (!contract?.is_valid_to_sell || contract?.is_sold || contract?.is_expired) return null;
  const profit = Number(contract.profit);
  if (!Number.isFinite(profit) || profit <= 0) return null;
  return { sell: Number(contract.contract_id), price: 0 };
}

export function evaluateEntryGuards(state, now = Date.now()) {
  const limits = EXECUTION_LIMITS;
  const checks = {
    engineRunning: state?.status === "RUNNING" && state?.tradingEnabled === true,
    demoOnly: state?.accountType === "demo" && state?.currency === limits.currency && state?.realTradingEnabled === false,
    demoConnection: state?.derivAuthorized === true && state?.derivConnected === true,
    heartbeat: state?.heartbeatFresh === true,
    strategyVerified: state?.strategyVerified === true,
    marketVerified: state?.marketVerified === true,
    proposalAvailable: state?.proposalAvailable === true,
    newsFilterReady: state?.newsFilterReady === true,
    explicitStart: state?.explicitStart === true,
    oneContract: Number(state?.openContracts || 0) < limits.maxOpenContracts,
    balanceKnown: Number.isFinite(Number(state?.balance)) && Number(state?.balance) >= limits.stake,
    noCooldown: !(Number(state?.pauseUntil || 0) > now),
    noLossLock: Number(state?.consecutiveLosses || 0) < limits.maxConsecutiveLosses,
    sessionDrawdown: Number(state?.sessionStartBalance) > 0 &&
      Number(state?.balance) > Number(state?.sessionStartBalance) * (1 - limits.sessionDrawdownPct / 100)
  };
  return {
    allowed: Object.values(checks).every(Boolean),
    checks,
    blockedBy: Object.entries(checks).filter(([, passed]) => !passed).map(([name]) => name)
  };
}

export function updateLossStreak(state, settledProfit, now = Date.now()) {
  const profit = Number(settledProfit);
  if (!Number.isFinite(profit)) throw new Error("A final settled profit value is required");
  const nextLosses = profit < 0 ? Number(state?.consecutiveLosses || 0) + 1 : 0;
  const paused = nextLosses >= EXECUTION_LIMITS.maxConsecutiveLosses;
  return {
    consecutiveLosses: paused ? 0 : nextLosses,
    pauseUntil: paused ? now + EXECUTION_LIMITS.cooldownMinutes * 60_000 : Number(state?.pauseUntil || 0)
  };
}
