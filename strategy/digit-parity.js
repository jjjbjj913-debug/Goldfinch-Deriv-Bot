// Digit Even/Odd signal filter. Research/signal only; never places orders.
// A side is eligible only when its Wilson lower confidence bound exceeds
// that side's quoted break-even win rate. This is deliberately conservative.
function wilsonLower(successes, samples, z = 1.96) {
  if (!Number.isInteger(successes) || !Number.isInteger(samples) ||
      samples <= 0 || successes < 0 || successes > samples) return null;
  const p = successes / samples;
  const z2 = z * z;
  const denominator = 1 + z2 / samples;
  const center = p + z2 / (2 * samples);
  const spread = z * Math.sqrt((p * (1 - p) + z2 / (4 * samples)) / samples);
  return (center - spread) / denominator;
}

export function evaluateDigitParity({
  digits,
  evenBreakEven,
  oddBreakEven,
  window = 500,
  minSamples = 200,
  confidenceZ = 1.96
}) {
  if (!Array.isArray(digits) || !Number.isInteger(window) || window < 1 ||
      !Number.isInteger(minSamples) || minSamples < 1 ||
      !Number.isFinite(evenBreakEven) || evenBreakEven <= 0 || evenBreakEven >= 1 ||
      !Number.isFinite(oddBreakEven) || oddBreakEven <= 0 || oddBreakEven >= 1 ||
      !Number.isFinite(confidenceZ) || confidenceZ <= 0) {
    return { ok: false, reason: "INVALID_INPUT" };
  }
  const sample = digits.slice(-window);
  if (sample.length < minSamples ||
      sample.some(d => !Number.isInteger(d) || d < 0 || d > 9)) {
    return { ok: false, reason: "INSUFFICIENT_OR_INVALID_DIGIT_HISTORY", samples: sample.length };
  }
  const evenCount = sample.reduce((n, d) => n + (d % 2 === 0 ? 1 : 0), 0);
  const oddCount = sample.length - evenCount;
  const evenRate = evenCount / sample.length;
  const oddRate = oddCount / sample.length;
  const evenLower = wilsonLower(evenCount, sample.length, confidenceZ);
  const oddLower = wilsonLower(oddCount, sample.length, confidenceZ);
  const eligible = [];
  if (evenLower > evenBreakEven) eligible.push({
    side: "EVEN", estimate: evenRate, lowerBound: evenLower, breakEven: evenBreakEven
  });
  if (oddLower > oddBreakEven) eligible.push({
    side: "ODD", estimate: oddRate, lowerBound: oddLower, breakEven: oddBreakEven
  });
  eligible.sort((a, b) => (b.lowerBound - b.breakEven) - (a.lowerBound - a.breakEven));
  if (!eligible.length) {
    return {
      ok: false, reason: "NO_STATISTICAL_EDGE_OVER_BREAK_EVEN",
      samples: sample.length, evenRate, oddRate, evenLower, oddLower,
      evenBreakEven, oddBreakEven
    };
  }
  return {
    ok: true, side: eligible[0].side, samples: sample.length,
    evenRate, oddRate, evenLower, oddLower,
    breakEven: eligible[0].breakEven, edgeLowerBound: eligible[0].lowerBound - eligible[0].breakEven
  };
}
