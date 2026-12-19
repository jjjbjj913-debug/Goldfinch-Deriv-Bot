import assert from "node:assert/strict";
import { effectivePipSize, finalDigit } from "./digit-scan.js";

assert.equal(effectivePipSize(0.01,3),0.01);
assert.equal(effectivePipSize(null,3),0.001);
assert.equal(finalDigit(123.4,effectivePipSize(0.01,3)),0);
assert.equal(finalDigit(123.45,0.01),5);
assert.equal(finalDigit(1.234,0.001),4);
assert.equal(finalDigit(123.45,null),null);
assert.equal(finalDigit("bad",0.01),null);
console.log("digit scan precision tests passed");