// Goldfinch port of XAU_ScanScalper_v8_0_OppositeDirection.mq5
// Signal research only. This module NEVER places orders.
export const DEFAULTS = Object.freeze({
  bars: 500, testFrac: 0.25, fitFrac: 0.60,
  fMin: 2, fMax: 20, sMin: 3, sMax: 60, mMin: 1, mMax: 10,
  targetMin: 0.10, targetMax: 1.00, targetStep: 0.05,
  hMin: 3, hMax: 10, minFit: 25, minVal: 12, minTest: 5,
  minHit: 0.52, minScore: 0.005, topK: 15, minCombos: 1,
  minVote: 0.60, atrPeriod: 14, regimePeriod: 100,
  minRatio: 0.5, maxRatio: 3.0, stopATR: 1.5,
  htfPeriod: 50, minContractDurationMinutes: 5, scanMaxMs: 30000
});

const mean = (a) => a.length ? a.reduce((x, y) => x + y, 0) / a.length : 0;
const clamp = (x, lo, hi) => Math.max(lo, Math.min(hi, x));

function signalAt(candles, prefix, i, fast, slow, momentum, mode) {
  const a = (prefix[i + 1] - prefix[i + 1 - fast]) / fast;
  const b = (prefix[i + 1] - prefix[i + 1 - slow]) / slow;
  const mm = candles[i].close - candles[i - momentum].close;
  const d = a > b && mm > 0 ? 1 : a < b && mm < 0 ? -1 : 0;
  return mode === 0 ? d : -d;
}

function evalBlind(candles, atr, spreadNorm, rule, i0, i1, stopATR) {
  let sum = 0, count = 0;
  for (let i = i0; i <= i1 - rule.h; i++) {
    if (!(atr[i] > 0)) continue;
    const d = rule.dirAt ? rule.dirAt(i) : 0;
    if (!d) continue;
    let hi = -Infinity, lo = Infinity;
    for (let k = 1; k <= rule.h; k++) {
      hi = Math.max(hi, candles[i + k].high);
      lo = Math.min(lo, candles[i + k].low);
    }
    const fav = (d > 0 ? hi - candles[i].close : candles[i].close - lo) / atr[i];
    const adv = (d > 0 ? candles[i].close - lo : hi - candles[i].close) / atr[i];
    let result;
    if (stopATR > 0 && adv >= stopATR) result = -stopATR;
    else if (fav >= rule.target) result = rule.target;
    else result = d * (candles[i + rule.h].close - candles[i].close) / atr[i];
    sum += result - spreadNorm[i];
    count++;
  }
  return { expectancy: count ? sum / count : 0, count };
}

export function scanRollingV8(inputCandles, options = {}) {
  const o = { ...DEFAULTS, ...options };
  const candles = inputCandles.map(c => ({
    time: Number(c.time), open: Number(c.open), high: Number(c.high),
    low: Number(c.low), close: Number(c.close)
  }));
  const n = candles.length;
  const N = Math.max(60, o.bars);
  const warm = Math.max(o.sMax, o.mMax, o.atrPeriod, o.regimePeriod);
  const last = n - 1, from = last - N;
  if (n < warm + N + 2 || from < warm) {
    return { ok: false, reason: "INSUFFICIENT_CANDLE_HISTORY", required: warm + N + 2, received: n };
  }
  if (candles.some(c => !Number.isFinite(c.close) || !Number.isFinite(c.high) ||
      !Number.isFinite(c.low) || c.high < c.low)) {
    return { ok: false, reason: "INVALID_CANDLE_DATA" };
  }

  const prefix = new Float64Array(n + 1);
  const trPrefix = new Float64Array(n + 1);
  for (let i = 0; i < n; i++) {
    prefix[i + 1] = prefix[i] + candles[i].close;
    let tr = candles[i].high - candles[i].low;
    if (i > 0) tr = Math.max(tr,
      Math.abs(candles[i].high - candles[i - 1].close),
      Math.abs(candles[i].low - candles[i - 1].close));
    trPrefix[i + 1] = trPrefix[i] + tr;
  }

  const atr = new Float64Array(n);
  const spreadNorm = new Float64Array(n);
  const ok = new Uint8Array(n);
  const spreadPrice = Math.max(0, Number(o.spreadPrice || 0));
  for (let i = from; i <= last; i++) {
    atr[i] = (trPrefix[i + 1] - trPrefix[i + 1 - o.atrPeriod]) / o.atrPeriod;
    if (atr[i] > 0) {
      ok[i] = 1;
      spreadNorm[i] = spreadPrice / atr[i];
    }
  }
  const atrNow = atr[last];
  const base = (trPrefix[last + 1] - trPrefix[last + 1 - o.regimePeriod]) / o.regimePeriod;
  if (!(atrNow > 0 && base > 0)) return { ok: false, reason: "NO_VOLATILITY_DATA" };
  const ratio = atrNow / base;
  if (ratio < o.minRatio || ratio > o.maxRatio) {
    return { ok: false, reason: "VOLATILITY_REGIME_FILTER", ratio };
  }

  const hMin = Math.max(1, o.hMin, o.minContractDurationMinutes);
  const hMax = Math.min(o.hMax, Math.floor(N / 4));
  if (hMax < hMin) return { ok: false, reason: "HORIZON_RANGE_INVALID" };
  const horizons = hMax - hMin + 1;
  const step = Math.max(0.01, o.targetStep);
  const targetCount = Math.max(1, Math.round((o.targetMax - o.targetMin) / step) + 1);
  const targets = Array.from({ length: targetCount }, (_, i) => o.targetMin + i * step);
  const testStart = from + N - Math.round(N * clamp(o.testFrac, 0.1, 0.5));
  const selectEnd = testStart - 1;
  const split = from + Math.round((testStart - from) * o.fitFrac);
  const top = [];
  let combosTested = 0, timedOut = false;
  const started = Date.now();

  // Per-horizon outcomes are calculated once, rather than recalculated for every rule.
  const outcomes = [];
  for (let h = 0; h < horizons; h++) {
    const H = hMin + h;
    const rows = new Array(n);
    for (let i = from; i <= last - H; i++) {
      if (!ok[i]) continue;
      let hi = -Infinity, lo = Infinity;
      for (let k = 1; k <= H; k++) {
        hi = Math.max(hi, candles[i + k].high);
        lo = Math.min(lo, candles[i + k].low);
      }
      const buyFav = (hi - candles[i].close) / atr[i];
      const sellFav = (candles[i].close - lo) / atr[i];
      rows[i] = {
        buyHits: clamp(Math.floor((buyFav - o.targetMin) / step + 1e-9) + 1, 0, targetCount),
        sellHits: clamp(Math.floor((sellFav - o.targetMin) / step + 1e-9) + 1, 0, targetCount),
        end: (candles[i + H].close - candles[i].close) / atr[i],
        stopBuy: o.stopATR > 0 && sellFav >= o.stopATR,
        stopSell: o.stopATR > 0 && buyFav >= o.stopATR
      };
    }
    outcomes.push(rows);
  }

  const insertTop = (candidate, limit = 50) => {
    if (top.length >= limit && candidate.score <= top[top.length - 1].score) return;
    let at = top.findIndex(x => x.score < candidate.score);
    if (at < 0) at = top.length;
    top.splice(at, 0, candidate);
    if (top.length > limit) top.pop();
  };

  outer:
  for (let f = o.fMin; f <= o.fMax; f++) {
    for (let s = Math.max(o.sMin, f + 1); s <= o.sMax; s++) {
      for (let m = o.mMin; m <= o.mMax; m++) {
        for (let mode = 0; mode < 2; mode++) {
          if (Date.now() - started > o.scanMaxMs) { timedOut = true; break outer; }
          combosTested++;
          const dirs = new Int8Array(n);
          dirs[last] = ok[last] ? signalAt(candles, prefix, last, f, s, m, mode) : 0;
          if (!dirs[last]) continue;
          for (let i = from; i <= selectEnd; i++) {
            dirs[i] = ok[i] ? signalAt(candles, prefix, i, f, s, m, mode) : 0;
          }
          let best = null;
          for (let h = 0; h < horizons; h++) {
            const H = hMin + h, rows = outcomes[h];
            const fitCount = new Int32Array(targetCount + 1);
            const valCount = new Int32Array(targetCount + 1);
            const fitEnd = new Float64Array(targetCount + 1);
            const valEnd = new Float64Array(targetCount + 1);
            let cf = 0, cv = 0, sf = 0, sv = 0;
            const iEnd = Math.min(selectEnd, last - H);
            for (let i = from; i <= iEnd; i++) {
              const d = dirs[i], row = rows[i];
              if (!d || !row) continue;
              const stop = d > 0 ? row.stopBuy : row.stopSell;
              const k = stop ? 0 : (d > 0 ? row.buyHits : row.sellHits);
              const e = stop ? -o.stopATR : d * row.end;
              if (i < split) { cf++; sf += spreadNorm[i]; fitCount[k]++; fitEnd[k] += e; }
              else { cv++; sv += spreadNorm[i]; valCount[k]++; valEnd[k] += e; }
            }
            if (cf < o.minFit || cv < o.minVal) continue;
            let pf = 0, pv = 0, pef = 0, pev = 0;
            for (let t = 0; t < targetCount; t++) {
              pf += fitCount[t]; pv += valCount[t];
              pef += fitEnd[t]; pev += valEnd[t];
              const hitF = cf - pf, hitV = cv - pv;
              const score = Math.min(
                (hitF * targets[t] + pef - sf) / cf,
                (hitV * targets[t] + pev - sv) / cv
              );
              const hitRate = (hitF + hitV) / (cf + cv);
              if (score <= o.minScore || hitRate < o.minHit) continue;
              if (!best || score > best.score) {
                best = { f, s, m, mode, h: H, target: targets[t], score, hitRate, dir: dirs[last] };
              }
            }
          }
          if (best) insertTop(best);
        }
      }
    }
  }

  const beforeBlind = top.length;
  const survivors = [];
  for (const candidate of top) {
    const rule = { ...candidate, dirAt: i => signalAt(candles, prefix, i, candidate.f, candidate.s, candidate.m, candidate.mode) };
    const blind = evalBlind(candles, atr, spreadNorm, rule, testStart, last, o.stopATR);
    if (blind.count < o.minTest || blind.expectancy <= 0) continue;
    survivors.push({ ...candidate, score: Math.min(candidate.score, blind.expectancy), blindCount: blind.count, blindExpectancy: blind.expectancy });
  }
  survivors.sort((a, b) => b.score - a.score);
  const finalists = survivors.slice(0, clamp(o.topK, 1, 50));
  if (finalists.length < o.minCombos) {
    return { ok: false, reason: "INSUFFICIENT_BLIND_TEST_SURVIVORS", tested: combosTested, candidatesBeforeBlind: beforeBlind, survivors: finalists.length, timedOut };
  }

  let buyWeight = 0, sellWeight = 0;
  for (const c of finalists) {
    const weight = Math.max(c.score, 1e-6);
    if (c.dir > 0) buyWeight += weight; else sellWeight += weight;
  }
  const total = buyWeight + sellWeight;
  const scannerDirection = buyWeight / total >= o.minVote ? 1 :
    sellWeight / total >= o.minVote ? -1 : 0;
  if (!scannerDirection) {
    return { ok: false, reason: "VOTE_SPLIT", buyShare: buyWeight / total, sellShare: sellWeight / total, tested: combosTested, finalists, timedOut };
  }

  const htf = Array.isArray(options.htfCloses) ? options.htfCloses.slice(-o.htfPeriod).map(Number) : [];
  if (options.requireHtf !== false) {
    if (htf.length !== o.htfPeriod || htf.some(x => !Number.isFinite(x))) {
      return { ok: false, reason: "HTF_HISTORY_REQUIRED", scannerDirection, tested: combosTested, finalists, timedOut };
    }
    const htfMean = mean(htf);
    if ((scannerDirection > 0 && candles[last].close < htfMean) ||
        (scannerDirection < 0 && candles[last].close > htfMean)) {
      return { ok: false, reason: "HIGHER_TIMEFRAME_FILTER", scannerDirection, htfMean, tested: combosTested, finalists, timedOut };
    }
  }
  const chosen = finalists.find(c => c.dir === scannerDirection);
  if (!chosen) return { ok: false, reason: "NO_MATCHING_VOTE_CANDIDATE", scannerDirection, finalists, tested: combosTested, timedOut };
  return {
    ok: true, scannerDirection, executionDirection: -scannerDirection,
    executionContract: scannerDirection > 0 ? "PUT" : "CALL",
    durationMinutes: chosen.h, targetATR: chosen.target,
    voteShare: Math.max(buyWeight, sellWeight) / total,
    selected: chosen, finalists, tested: combosTested, timedOut, atr: atrNow, regimeRatio: ratio
  };
}

// User-approved execution constraints are constants, not strategy inputs.
export const EXECUTION_LIMITS = Object.freeze({
  accountType: "demo",
  currency: "USD",
  stake: 1,
  maxOpenContracts: 1,
  maxConsecutiveLosses: 3,
  cooldownMinutes: 30,
  sessionDrawdownPct: 4,
  allowRealAccount: false,
  enabledByDefault: false
});
