// Pure demo-session risk state. Persist state atomically with order lifecycle in the supervisor.
export function newSession({stake, balance, market, takeProfit, stopLoss}) {
  if (!Number.isFinite(stake) || stake <= 0 || !Number.isFinite(balance) || balance <= 0 ||
      !Number.isFinite(takeProfit) || takeProfit <= 0 || !Number.isFinite(stopLoss) || stopLoss <= 0 ||
      typeof market !== 'string' || !market) throw Error('INVALID_CONFIG');
  return {stake, market, takeProfit, stopLoss, initialBalance:balance, pnl:0,
    losses:0, running:true, open:null, stopReason:null};
}
export function stopSession(s, reason='USER_STOP') {
  return {...s, running:false, stopReason:reason};
}
// Reserve before submitting an order; a pending or uncertain order blocks all new entries.
export function reserveEntry(s, id) {
  if (!s.running || s.open || !id) throw Error('ENTRY_BLOCKED');
  return {...s, open:{id, status:'pending'}};
}
export function markOpen(s, id, contractId) {
  if (!s.open || s.open.id !== id || !contractId) throw Error('ORDER_MISMATCH');
  return {...s, open:{id, contractId, status:'open'}};
}
export function settle(s, contractId, profit) {
  if (!s.open || s.open.contractId !== contractId || !Number.isFinite(profit)) throw Error('SETTLEMENT_MISMATCH');
  const pnl=s.pnl+profit, losses=profit<0?s.losses+1:profit>0?0:s.losses;
  let next={...s, open:null, pnl, losses};
  if (losses>=3) return stopSession(next,'THREE_LOSSES');
  if (pnl<=-s.initialBalance*0.04) return stopSession(next,'DRAWDOWN');
  if (pnl>=s.takeProfit) return stopSession(next,'TAKE_PROFIT');
  if (pnl<=-s.stopLoss) return stopSession(next,'STOP_LOSS');
  return next;
}
