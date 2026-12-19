// Conservative walk-forward validator for one-tick Digit Even/Odd.
// Predictions are made from the preceding 100 ticks and scored only on a later holdout.
function wilsonLower(successes, samples, z = 2.81) {
  if (!Number.isInteger(successes) || !Number.isInteger(samples) || samples <= 0 ||
      successes < 0 || successes > samples) return null;
  const p = successes / samples, z2 = z * z;
  return (p + z2 / (2 * samples) - z * Math.sqrt((p * (1 - p) + z2 / (4 * samples)) / samples)) /
    (1 + z2 / samples);
}

export function evaluateDigitParity({
  digits, evenBreakEven, oddBreakEven, lookback = 100,
  holdout = 800, minPredictions = 200, safetyMargin = 0.02,
  confidenceZ = 2.81, segmentCount = 4, minSegmentPredictions = 30
}) {
  if (!Array.isArray(digits) || digits.some(d => !Number.isInteger(d) || d < 0 || d > 9) ||
      !Number.isFinite(evenBreakEven) || evenBreakEven <= 0 || evenBreakEven >= 1 ||
      !Number.isFinite(oddBreakEven) || oddBreakEven <= 0 || oddBreakEven >= 1 ||
      !Number.isInteger(lookback) || lookback < 20 ||
      !Number.isInteger(holdout) || holdout < 200 || holdout % segmentCount !== 0 ||
      !Number.isInteger(minPredictions) || minPredictions < 10 ||
      !Number.isFinite(safetyMargin) || safetyMargin < 0 ||
      !Number.isFinite(confidenceZ) || confidenceZ <= 0 ||
      !Number.isInteger(segmentCount) || segmentCount < 2 ||
      !Number.isInteger(minSegmentPredictions) || minSegmentPredictions < 10) {
    return { ok: false, reason: "INVALID_INPUT" };
  }
  if (digits.length < lookback + holdout) {
    return { ok: false, reason: "INSUFFICIENT_WALK_FORWARD_HISTORY",
      required: lookback + holdout, received: digits.length };
  }
  const start = digits.length - holdout;
  const stats = {
    EVEN: { predictions: 0, wins: 0, segments: [] },
    ODD: { predictions: 0, wins: 0, segments: [] }
  };
  const segmentLength = holdout / segmentCount;
  for (let i = start; i < digits.length; i++) {
    let even = 0;
    for (let j = i - lookback; j < i; j++) if (digits[j] % 2 === 0) even++;
    const side = even * 2 === lookback ? null : even * 2 > lookback ? "EVEN" : "ODD";
    if (!side) continue;
    const hit = (digits[i] % 2 === 0) === (side === "EVEN");
    const segmentIndex = Math.floor((i - start) / segmentLength);
    const x = stats[side];
    x.predictions++;
    if (hit) x.wins++;
    if (!x.segments[segmentIndex]) x.segments[segmentIndex] = { predictions: 0, wins: 0 };
    x.segments[segmentIndex].predictions++;
    if (hit) x.segments[segmentIndex].wins++;
  }
  const current = digits.slice(-lookback);
  const evenCurrent = current.filter(d => d % 2 === 0).length;
  const currentSide = evenCurrent * 2 === lookback ? null :
    evenCurrent * 2 > lookback ? "EVEN" : "ODD";
  const breakEven = { EVEN: evenBreakEven, ODD: oddBreakEven };
  const evaluated = {};
  for (const side of ["EVEN", "ODD"]) {
    const x = stats[side], rate = x.predictions ? x.wins / x.predictions : null;
    const lower = x.predictions ? wilsonLower(x.wins, x.predictions, confidenceZ) : null;
    const segments = Array.from({ length: segmentCount }, (_, index) => {
      const part = x.segments[index] || { predictions: 0, wins: 0 };
      const hitRate = part.predictions ? part.wins / part.predictions : null;
      return {
        index: index + 1, predictions: part.predictions, wins: part.wins,
        hitRate, eligible: part.predictions >= minSegmentPredictions &&
          hitRate !== null && hitRate > breakEven[side]
      };
    });
    evaluated[side] = {
      predictions: x.predictions, wins: x.wins,
      hitRate: rate, lowerBound: lower, breakEven: breakEven[side],
      requiredLowerBound: breakEven[side] + safetyMargin,
      segments,
      consistent: segments.every(part => part.eligible),
      eligible: x.predictions >= minPredictions && lower > breakEven[side] + safetyMargin &&
        segments.every(part => part.eligible)
    };
  }
  const chosen = currentSide && evaluated[currentSide].eligible ? currentSide : null;
  return {
    ok: Boolean(chosen), reason: chosen ? "WALK_FORWARD_EDGE_VALIDATED" : "NO_VALIDATED_WALK_FORWARD_EDGE",
    side: chosen, currentSide, lookback, holdout, segmentCount, minSegmentPredictions,
    confidence: "conservative one-sided Wilson bound, z=2.81 (Bonferroni-adjusted for 20 market/side comparisons)",
    safetyMargin, even: evaluated.EVEN, odd: evaluated.ODD
  };
}
