import assert from "node:assert/strict";
import { finalDigit } from "./digit-scan.js";

assert.equal(finalDigit(123.4,0.01),0);
assert.equal(finalDigit(123.45,0.01),5);
assert.equal(finalDigit(1.234,0.001),4);
assert.equal(finalDigit(123.45,null),null);
assert.equal(finalDigit("bad",0.01),null);
console.log("digit scan precision tests passed");