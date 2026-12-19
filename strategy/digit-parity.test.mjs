import assert from "node:assert/strict";
import { evaluateDigitParity } from "./digit-parity.js";

const short=evaluateDigitParity({digits:Array(500).fill(2),evenBreakEven:.55,oddBreakEven:.55});
assert.equal(short.reason,"INSUFFICIENT_WALK_FORWARD_HISTORY");

const fair=evaluateDigitParity({
  digits:Array.from({length:1500},(_,i)=>i%10),
  evenBreakEven:.5,oddBreakEven:.5
});
assert.equal(fair.reason,"NO_VALIDATED_WALK_FORWARD_EDGE");

const invalid=evaluateDigitParity({
  digits:[0,1,2,10],evenBreakEven:.5,oddBreakEven:.5
});
assert.equal(invalid.reason,"INVALID_INPUT");

const persistentOdd=evaluateDigitParity({
  digits:Array.from({length:1500},(_,i)=>[1,3,5,7,9,1,3,5,7,0][i%10]),
  evenBreakEven:.60,oddBreakEven:.60
});
assert.equal(persistentOdd.ok,true);
assert.equal(persistentOdd.side,"ODD");
assert.ok(persistentOdd.odd.predictions>=200);
assert.equal(persistentOdd.odd.segments.length,4);
assert.ok(persistentOdd.odd.segments.every(s=>s.eligible));
assert.ok(persistentOdd.odd.lowerBound>.62);

const regimeBreak=evaluateDigitParity({
  digits:Array.from({length:1500},(_,i)=>i<900?[1,3,5,7,9,1,3,5,7,0][i%10]:[0,2,4,6,8,0,2,4,6,1][i%10]),
  evenBreakEven:.5,oddBreakEven:.5
});
assert.equal(regimeBreak.ok,false);
console.log("digit parity walk-forward tests passed");
