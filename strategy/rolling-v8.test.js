import test from "node:test";
import assert from "node:assert/strict";
import { scanRollingV8, EXECUTION_LIMITS } from "./rolling-v8.js";
import {
  buildProposalRequest, buildBuyRequest, buildOpenContractSubscription,
  buildEarlyProfitExit, evaluateEntryGuards, updateLossStreak
} from "./deriv-options.js";

function sampleCandles() {
  const rows = [];
  let price = 2000;
  for (let i = 0; i < 650; i++) {
    const open = price;
    price += Math.sin(i / 9) * 0.8 + (i % 37 < 20 ? 0.12 : -0.08);
    rows.push({
      time: 1700000000 + i * 60, open,
      high: Math.max(open, price) + 0.4,
      low: Math.min(open, price) - 0.4, close: price
    });
  }
  return rows;
}

test("rolling-v8 returns an opposite Deriv direction and supported duration", () => {
  const htfCloses = Array.from({ length: 50 }, (_, i) => 2000 + i * 0.1);
  const result = scanRollingV8(sampleCandles(), {
    fMin: 2, fMax: 3, sMin: 3, sMax: 4, mMin: 1, mMax: 2,
    hMin: 5, hMax: 6, targetMin: 0.1, targetMax: 0.2, targetStep: 0.1,
    minFit: 2, minVal: 2, minTest: 1, minHit: 0.1, minScore: -100,
    minCombos: 1, topK: 5, htfCloses, scanMaxMs: 3000
  });
  assert.equal(result.ok, true);
  assert.equal(result.executionDirection, -result.scannerDirection);
  assert.ok(result.durationMinutes >= 5 && result.durationMinutes <= 10);
});

test("proposal maps opposite scanner direction to Deriv CALL/PUT at one USD", () => {
  const put = buildProposalRequest({ ok: true, executionDirection: -1, durationMinutes: 5 }, "frxXAUUSD");
  const call = buildProposalRequest({ ok: true, executionDirection: 1, durationMinutes: 7 }, "frxXAUUSD");
  assert.equal(put.contract_type, "PUT");
  assert.equal(call.contract_type, "CALL");
  assert.equal(put.amount, 1);
  assert.equal(put.basis, "stake");
  assert.equal(put.duration_unit, "m");
  assert.throws(() => buildProposalRequest({ ok: true, executionDirection: -1, durationMinutes: 3 }, "frxXAUUSD"));
});

test("proposal must be fresh and valid before buy", () => {
  assert.deepEqual(buildBuyRequest({ id: "proposal-id", ask_price: 1.12 }), {
    buy: "proposal-id", price: 1.12, req_id: 81002
  });
  assert.throws(() => buildBuyRequest({ id: "proposal-id", ask_price: 0 }));
  assert.deepEqual(buildOpenContractSubscription(12345).proposal_open_contract, 1);
});

test("early exit is only suggested for a valid-to-sell profitable contract", () => {
  assert.equal(buildEarlyProfitExit({ contract_id: 123, is_valid_to_sell: true, profit: 0.01 }).price, 0);
  assert.equal(buildEarlyProfitExit({ contract_id: 123, is_valid_to_sell: false, profit: 1 }), null);
  assert.equal(buildEarlyProfitExit({ contract_id: 123, is_valid_to_sell: true, profit: -0.01 }), null);
});

test("entry guards fail closed by default and require all gates", () => {
  assert.equal(evaluateEntryGuards({}).allowed, false);
  const state = {
    status: "RUNNING", tradingEnabled: true, accountType: "demo", currency: "USD",
    realTradingEnabled: false, derivAuthorized: true, derivConnected: true,
    heartbeatFresh: true, strategyVerified: true, marketVerified: true,
    newsFilterReady: true, proposalAvailable: true, explicitStart: true, openContracts: 0, balance: 100,
    sessionStartBalance: 100, pauseUntil: 0, consecutiveLosses: 0
  };
  assert.equal(evaluateEntryGuards(state).allowed, true);
  assert.equal(evaluateEntryGuards({ ...state, realTradingEnabled: true }).allowed, false);
  assert.equal(evaluateEntryGuards({ ...state, proposalAvailable: false }).allowed, false);
  assert.equal(evaluateEntryGuards({ ...state, balance: 95 }).allowed, false);
  assert.equal(EXECUTION_LIMITS.maxOpenContracts, 1);
});

test("third consecutive loss starts a 30-minute cooldown", () => {
  const result = updateLossStreak({ consecutiveLosses: 2 }, -1, 1000);
  assert.equal(result.consecutiveLosses, 0);
  assert.equal(result.pauseUntil, 1000 + 30 * 60 * 1000);
});
