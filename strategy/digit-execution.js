import { markOpen, reserveEntry, settle, stopSession } from "./demo-risk.js";

const API = "https://api.derivws.com";
const BRIDGE = "https://goldfinch-telegram-miniapp.vercel.app/api/deriv/bridge";
const SIGNAL_SCAN = "https://goldfinch-telegram-miniapp.vercel.app/api/deriv/digit-scan";

async function getValidatedSide(market, stake) {
  const scanUrl = new URL(SIGNAL_SCAN);
  scanUrl.searchParams.set("stake", String(stake));
  const response = await fetch(scanUrl.toString(), { headers: { Accept: "application/json" }, signal: AbortSignal.timeout(32000), cache: "no-store" });
  if (!response.ok) throw new Error("SIGNAL_SCAN_UNAVAILABLE");
  const scan = await response.json();
  if (!scan?.ok || !Array.isArray(scan.markets)) throw new Error("SIGNAL_SCAN_INCOMPLETE");
  const row = scan.markets.find(x => x.symbol === market);
  if (!row?.walk_forward?.ok || !["EVEN", "ODD"].includes(row.walk_forward.side)) return null;
  const quote = row.quotes?.[row.walk_forward.side];
  if (!quote?.available || !Number.isFinite(quote.break_even_win_rate_pct)) throw new Error("VALIDATED_SIDE_QUOTE_UNAVAILABLE");
  return { side: row.walk_forward.side, validation: row.walk_forward };
}

async function executeThroughVerifiedBridge({env,accountId,market,stake,side}) {
  if(!env.DERIV_PAT||!env.DERIV_APP_ID||!env.GOLDFINCH_CONTROL_KEY) throw new Error("DERIV_BRIDGE_CREDENTIALS_MISSING");
  const otpResponse=await fetch(API+"/trading/v1/options/accounts/"+encodeURIComponent(accountId)+"/otp",{
    method:"POST",
    headers:{Authorization:"Bearer "+env.DERIV_PAT,"Deriv-App-ID":String(env.DERIV_APP_ID),Accept:"application/json"},
    signal:AbortSignal.timeout(12000)
  });
  if(!otpResponse.ok) throw new Error("DERIV_OTP_HTTP_"+otpResponse.status);
  const otpBody=await otpResponse.json();
  const otpUrl=otpBody?.data?.url;
  if(typeof otpUrl!=="string"||!otpUrl.startsWith("wss://api.derivws.com/trading/v1/options/ws/demo?")) throw new Error("DEMO_OTP_URL_REQUIRED");
  const requestBody=JSON.stringify({action:"digit",otp_url:otpUrl,market,stake,side});
  const stamp=String(Date.now());
  const key=await crypto.subtle.importKey("raw",new TextEncoder().encode(env.GOLDFINCH_CONTROL_KEY),{name:"HMAC",hash:"SHA-256"},false,["sign"]);
  const mac=new Uint8Array(await crypto.subtle.sign("HMAC",key,new TextEncoder().encode(stamp+"."+requestBody)));
  const signature=Array.from(mac,b=>b.toString(16).padStart(2,"0")).join("");
  let response;
  try {
    response=await fetch(BRIDGE,{method:"POST",headers:{"content-type":"application/json","x-goldfinch-timestamp":stamp,"x-goldfinch-signature":signature},body:requestBody,signal:AbortSignal.timeout(45000)});
  } catch {
    throw new Error("BUY_RESULT_UNCERTAIN");
  }
  let result;
  try { result=await response.json(); } catch { throw new Error("BRIDGE_INVALID_RESPONSE"); }
  if(!response.ok||!result.ok) {
    if(["BUY_RESULT_UNCERTAIN","SETTLEMENT_STREAM_ERROR","SETTLEMENT_PROFIT_MISSING"].includes(result.reason)) throw new Error(result.reason);
    throw new Error(result.reason||"DERIV_BRIDGE_EXECUTION_FAILED");
  }
  return result;
}

/**
 * Executes the complete Digit contract lifecycle through the Vercel bridge,
 * the same network path already verified by the authenticated balance probe.
 */
export async function executeDigitEvenOdd({
  env, accountId, market, stake, side, onBought
}) {
  if(!accountId||!/^(R_(10|25|50|75|100)|1HZ(10|25|50|75|100)V)$/.test(market||"")||
    !Number.isFinite(stake)||stake<0.35||stake>5||!["EVEN","ODD"].includes(side))
    throw new Error("INVALID_DEMO_TRADE_CONFIG");
  const result=await executeThroughVerifiedBridge({env,accountId,market,stake,side});
  const contractId=result.contract_id;
  if(!contractId) throw new Error("BUY_RESULT_UNCERTAIN");
  await onBought({
    contractId,proposalId:result.proposal_id||null,side,stake,
    buyPrice:null,transactionId:null
  });
  return {
    contractId,proposalId:result.proposal_id||null,side,stake,
    profit:Number(result.profit),status:result.status||"settled",
    entrySpot:result.entry_spot??null,exitSpot:result.exit_spot??null,
    settledAt:Number(result.settled_at)||Date.now()
  };
}

export async function recordDigitSettlement(storage, session, contractId, result) {
  const latest = await storage.get("session") || session;
  const next = settle(latest, contractId, result.profit);
  const ledger = await storage.get("trade_ledger") || [];
  ledger.push({
    contractId: String(contractId), side: result.side, stake: result.stake,
    profit: result.profit, pnlAfter: next.pnl, consecutiveLosses: next.losses,
    status: result.status, settledAt: result.settledAt
  });
  await storage.put("trade_ledger", ledger.slice(-500));
  await storage.put("session", next);
  return next;
}


async function executeThroughContractBridge({env,accountId,market,stake,contractType,barrier,duration=1,durationUnit="t"}) {
  if(!env.DERIV_PAT||!env.DERIV_APP_ID||!env.GOLDFINCH_CONTROL_KEY) throw new Error("DERIV_BRIDGE_CREDENTIALS_MISSING");
  const otpResponse=await fetch(API+"/trading/v1/options/accounts/"+encodeURIComponent(accountId)+"/otp",{
    method:"POST",headers:{Authorization:"Bearer "+env.DERIV_PAT,"Deriv-App-ID":String(env.DERIV_APP_ID),Accept:"application/json"},signal:AbortSignal.timeout(12000)
  });
  if(!otpResponse.ok) throw new Error("DERIV_OTP_HTTP_"+otpResponse.status);
  const otpBody=await otpResponse.json(),otpUrl=otpBody?.data?.url;
  if(typeof otpUrl!=="string"||!otpUrl.startsWith("wss://api.derivws.com/trading/v1/options/ws/demo?")) throw new Error("DEMO_OTP_URL_REQUIRED");
  const requestBody=JSON.stringify({action:"contract",otp_url:otpUrl,market,stake,contract_type:contractType,barrier,duration,duration_unit:durationUnit});
  const stamp=String(Date.now()),key=await crypto.subtle.importKey("raw",new TextEncoder().encode(env.GOLDFINCH_CONTROL_KEY),{name:"HMAC",hash:"SHA-256"},false,["sign"]);
  const mac=new Uint8Array(await crypto.subtle.sign("HMAC",key,new TextEncoder().encode(stamp+"."+requestBody)));
  const signature=Array.from(mac,b=>b.toString(16).padStart(2,"0")).join("");
  let response;
  try{response=await fetch(BRIDGE,{method:"POST",headers:{"content-type":"application/json","x-goldfinch-timestamp":stamp,"x-goldfinch-signature":signature},body:requestBody,signal:AbortSignal.timeout(45000)});}
  catch{throw new Error("BUY_RESULT_UNCERTAIN");}
  let result;try{result=await response.json();}catch{throw new Error("BRIDGE_INVALID_RESPONSE");}
  if(!response.ok||!result.ok){if(["BUY_RESULT_UNCERTAIN","SETTLEMENT_STREAM_ERROR","SETTLEMENT_PROFIT_MISSING"].includes(result.reason))throw new Error(result.reason);throw new Error(result.reason||"DERIV_BRIDGE_EXECUTION_FAILED");}
  return result;
}

/** Auto-selects only a contract that clears quoted break-even and four-window holdout validation. */
export async function runDemoContractStep({storage,env,accountId,session}) {
  if(!session?.running||session.open) throw new Error("ENTRY_BLOCKED");
  const cacheKey="contract_scan:"+session.market+":"+session.stake;
  let scan=await storage.get(cacheKey);
  if(!scan||Date.now()-scan.cachedAt>15000){
    const url=new URL("https://goldfinch-telegram-miniapp.vercel.app/api/deriv/contract-scan");
    url.searchParams.set("market",session.market);url.searchParams.set("stake",String(session.stake));
    try{
      const response=await fetch(url.toString(),{headers:{Accept:"application/json"},signal:AbortSignal.timeout(25000),cache:"no-store"});
      if(!response.ok)return {session,skipped:true,reason:"CONTRACT_SCAN_HTTP_"+response.status};
      scan=await response.json();
      if(!scan?.ok)return {session,skipped:true,reason:scan?.reason||"CONTRACT_SCAN_INCOMPLETE"};
      await storage.put(cacheKey,{...scan,cachedAt:Date.now()});
    }catch(error){return {session,skipped:true,reason:error?.message||"CONTRACT_SCAN_UNAVAILABLE"};}
  }
  const selected=scan.selected;
  if(!selected?.contract_type||!selected.ok) return {session,skipped:true,reason:scan.reason||"NO_VALIDATED_CONTRACT"};
  const orderId=crypto.randomUUID();
  let pending=reserveEntry(session,orderId);
  pending={...pending,nextContractType:selected.contract_type,nextBarrier:selected.barrier??null};
  await storage.put("session",pending);
  try{
    const result=await executeThroughContractBridge({env,accountId,market:session.market,stake:session.stake,
      contractType:selected.contract_type,barrier:selected.barrier??null,duration:selected.duration??1,durationUnit:selected.duration_unit??"t"});
    if(!result.contract_id) throw new Error("BUY_RESULT_UNCERTAIN");
    pending=markOpen(pending,orderId,result.contract_id);
    pending={...pending,open:{...pending.open,side:selected.contract_type,barrier:selected.barrier??null,stake:session.stake}};
    await storage.put("session",pending);
    const settled=settle(pending,result.contract_id,Number(result.profit));
    const ledger=await storage.get("trade_ledger")||[];
    ledger.push({contractId:String(result.contract_id),side:selected.contract_type,barrier:selected.barrier??null,stake:session.stake,
      profit:Number(result.profit),pnlAfter:settled.pnl,consecutiveLosses:settled.losses,status:result.status,settledAt:Number(result.settled_at)||Date.now(),
      validation:{hit_rate_pct:selected.hit_rate_pct,lower_bound_pct:selected.lower_bound_pct,break_even_pct:selected.break_even_pct,windows:selected.windows}});
    await storage.put("trade_ledger",ledger.slice(-500));
    await storage.put("session",{...settled,lastTrade:{contract_type:selected.contract_type,barrier:selected.barrier??null,profit:Number(result.profit),validation:selected}});
    return {session:settled,result,validation:selected};
  }catch(error){
    if(["BUY_RESULT_UNCERTAIN","SETTLEMENT_TIMEOUT","SETTLEMENT_STREAM_ERROR","OPEN_CONTRACT_PERSIST_FAILED"].includes(error.message)){
      const locked=stopSession(pending,error.message);await storage.put("session",{...locked,executionError:error.message});throw error;
    }
    const recovered={...pending,open:null,lastExecutionError:error.message};await storage.put("session",recovered);throw error;
  }
}

export async function runDemoDigitStep({ storage, env, accountId, session }) {
  if (!session?.running || session.open) throw new Error("ENTRY_BLOCKED");
  // No entry unless the current market has a walk-forward-validated side.
  const signal = await getValidatedSide(session.market, session.stake);
  if (!signal) return { session, skipped: true, reason: "NO_VALIDATED_WALK_FORWARD_EDGE" };
  const { side, validation } = signal;
  const orderId = crypto.randomUUID();
  let pending = reserveEntry(session, orderId);
  pending = { ...pending, nextSide: side === "EVEN" ? "ODD" : "EVEN" };
  await storage.put("session", pending);

  try {
    const result = await executeDigitEvenOdd({
      env, accountId, market: session.market, stake: session.stake, side,
      onBought: async (trade) => {
        pending = markOpen(pending, orderId, trade.contractId);
        pending = { ...pending, open: { ...pending.open, side, stake: session.stake,
          proposalId: trade.proposalId, buyPrice: trade.buyPrice } };
        await storage.put("session", pending);
      }
    });
    const next = await recordDigitSettlement(storage, pending, result.contractId, result);
    if (next.running) await storage.put("session", { ...next, lastTrade: { ...result, signalValidation: validation } });
    return { session: next, result };
  } catch (error) {
    if (error.message === "BUY_RESULT_UNCERTAIN" || error.message === "SETTLEMENT_TIMEOUT" ||
        error.message === "SETTLEMENT_STREAM_ERROR" || error.message === "OPEN_CONTRACT_PERSIST_FAILED") {
      const locked = stopSession(pending, error.message);
      await storage.put("session", { ...locked, executionError: error.message });
      throw error;
    }
    const recovered = { ...pending, open: null, lastExecutionError: error.message };
    await storage.put("session", recovered);
    throw error;
  }
}
