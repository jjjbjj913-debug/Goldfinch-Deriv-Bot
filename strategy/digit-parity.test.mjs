import assert from "node:assert/strict";
import { evaluateDigitParity } from "./digit-parity.js";

const noHistory = evaluateDigitParity({
  digits: Array(100).fill(2), evenBreakEven: 0.55, oddBreakEven: 0.55
});
assert.equal(noHistory.reason, "INSUFFICIENT_OR_INVALID_DIGIT_HISTORY");

const fair = evaluateDigitParity({
  digits: Array.from({length: 500}, (_, i) => i % 10),
  evenBreakEven: 0.50, oddBreakEven: 0.50
});
assert.equal(fair.reason, "NO_STATISTICAL_EDGE_OVER_BREAK_EVEN");

const invalid = evaluateDigitParity({
  digits: [0, 1, 2, 10], evenBreakEven: 0.5, oddBreakEven: 0.5,
  window: 4, minSamples: 4
});
assert.equal(invalid.reason, "INSUFFICIENT_OR_INVALID_DIGIT_HISTORY");

const strongEven = evaluateDigitParity({
  digits: Array.from({length: 500}, (_, i) => i < 400 ? 2 : 1),
  evenBreakEven: 0.60, oddBreakEven: 0.60
});
assert.equal(strongEven.ok, true);
assert.equal(strongEven.side, "EVEN");
console.log("digit parity tests passed");
