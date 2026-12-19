import assert from 'node:assert/strict';
import {newSession,stopSession,reserveEntry,markOpen,settle} from './demo-risk.js';
const config={stake:1,balance:1000,market:'R_10',takeProfit:5,stopLoss:5};
assert.throws(()=>newSession({...config,stake:0}));
let s=newSession(config);
for(let i=1;i<=3;i++){
 s=reserveEntry(s,'order'+i);
 assert.throws(()=>reserveEntry(s,'duplicate'));
 s=markOpen(s,'order'+i,'contract'+i);
 s=settle(s,'contract'+i,-1);
}
assert.equal(s.running,false);
assert.equal(s.stopReason,'THREE_LOSSES');
assert.throws(()=>reserveEntry(s,'four'));
let t=newSession(config);
t=markOpen(reserveEntry(t,'a'),'a','c');
t=stopSession(t);
assert.equal(t.open.contractId,'c');
t=settle(t,'c',1);
assert.equal(t.running,false);
assert.equal(t.open,null);
assert.throws(()=>settle(t,'c',1));
let d=newSession({...config,stopLoss:100});
d=settle(markOpen(reserveEntry(d,'a'),'a','c'),'c',-40);
assert.equal(d.stopReason,'DRAWDOWN');
console.log('demo risk tests passed');
