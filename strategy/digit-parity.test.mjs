import assert from "node:assert/strict";
import { evaluateDigitParity } from "./digit-parity.js";

const short = evaluateDigitParity({
  digits: Array(100).fill(2), evenBreakEven: 0.55, oddBreakEven: 0.55
});
assert.equal(short.reason, "INSUFFICIENT_WALK_FORWARD_HISTORY");

const fair = evaluateDigitParity({
  digits: Array.from({length:500}, (_,i)=>i%10),
  evenBreakEven:0.5, oddBreakEven:0.5
});
assert.equal(fair.reason, "NO_VALIDATED_WALK_FORWARD_EDGE");

const invalid = evaluateDigitParity({
  digits:[0,1,2,10], evenBreakEven:0.5, oddBreakEven:0.5
});
assert.equal(invalid.reason, "INVALID_INPUT");

const persistentOdd = evaluateDigitParity({
  digits:Array.from({length:500},(_,i)=>i<421?2:1),
  evenBreakEven:0.60, oddBreakEven:0.60
});
assert.equal(persistentOdd.ok,true);
assert.equal(persistentOdd.side,"ODD");
assert.ok(persistentOdd.odd.predictions>=50);
assert.ok(persistentOdd.odd.lowerBound>0.62);
console.log("digit parity tests passed");