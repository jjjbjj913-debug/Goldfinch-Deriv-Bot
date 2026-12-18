import { DurableObject } from "cloudflare:workers";
import { scanRollingV8 } from "../strategy/rolling-v8.js";
const API="https://api.derivws.com",GOLD="frxXAUUSD";
const REQ={balance:71001,symbols:71002,contracts:71003,m1:71004,m15:71005,c5:71006,p5:71007,c10:71008,p10:71009};
const json=(x,s=200,h={})=>new Response(JSON.stringify(x),{status:s,headers:{"content-type":"application/json","cache-control":"no-store",...h}});
export class EngineSupervisor extends DurableObject{
 constructor(ctx,env){super(ctx,env);this.ctx=ctx;this.env=env;}
 async fetch(req){if(new URL(req.url).pathname!=="/health")return json({ok:false,error:"not_found"},404);if(!(await this.ctx.storage.getAlarm()))await this.alarm();return json(await this.snapshot());}
 async snapshot(){
  const hb=await this.ctx.storage.get("last_heartbeat"),d=await this.ctx.storage.get("deriv")||{};
  return{ok:true,worker_seen:Number.isFinite(hb)&&Date.now()-hb<90000,heartbeat_at:hb||null,status:"STOPPED",running:false,mode:"DEMO_ONLY",
   deriv_authorized:!!d.authorized,deriv_connected:!!d.connected,deriv_reason:d.reason||null,account:d.account||null,balance:d.balance??null,currency:d.currency||null,ws_probe:d.ws_probe||null,
   market_verified:!!d.market_verified,market_reason:d.market_reason||null,candles_count:d.candles_count||0,htf_candles_count:d.htf_candles_count||0,
   strategy_signal:d.signal||null,proposal_available_for_signal:!!d.proposal_available_for_signal,proposal_errors:d.proposal_errors||null,strategy_reason:d.strategy_reason||null,strategy_at:d.strategy_at||null,strategy_module:"rolling-v8-port-1",
   trading_enabled:false,real_trading_enabled:false,lock_reason:"STRATEGY_EXECUTION_AND_NEWS_FILTER_NOT_MIGRATED"};
 }
 async alarm(){let d;try{d=await this.probeDeriv();}catch{d={authorized:false,connected:false,reason:"DERIV_PROBE_ERROR"};}await this.ctx.storage.put("last_heartbeat",Date.now());await this.ctx.storage.put("deriv",d);await this.ctx.storage.setAlarm(Date.now()+30000);}
 async testBalanceWs(url){
  return new Promise(resolve=>{
   let done=false,opened=false;const ws=new WebSocket(url);
   const finish=reason=>{if(done)return;done=true;clearTimeout(timer);try{ws.close(1000,"balance diagnostic complete");}catch{}resolve({connected:opened,balance:null,reason});};
   const timer=setTimeout(()=>finish(opened?"WS_OPEN_NO_BALANCE":"WS_HANDSHAKE_TIMEOUT"),9000);
   ws.addEventListener("open",()=>{opened=true;ws.send(JSON.stringify({balance:1,req_id:71001}));});
   ws.addEventListener("message",e=>{let m;try{m=JSON.parse(e.data);}catch{return;}if(m?.error){finish("WS_BALANCE_API_ERROR_"+String(m.error.code||"UNKNOWN"));return;}if(m?.msg_type==="balance"||m?.balance){const b=m.balance||m,v=typeof b.balance==="number"?b.balance:null;if(v!==null&&!done){done=true;clearTimeout(timer);try{ws.close(1000,"balance received");}catch{}resolve({connected:true,balance:v,reason:"WS_AUTHENTICATED_BALANCE_RECEIVED"});}}});
   ws.addEventListener("error",()=>finish(opened?"WS_ERROR_AFTER_OPEN":"WS_HANDSHAKE_ERROR"));
   ws.addEventListener("close",e=>{if(!done)finish("WS_CLOSED_"+String(e.code||"UNKNOWN"));});
  });
 }
 async testMarketWs(){
  return new Promise(resolve=>{
   let done=false,opened=false;const got={},ids={symbols:72001,contracts:72002,m1:72003,m15:72004,c5:72005,p5:72006,c10:72007,p10:72008};
   const ws=new WebSocket("wss://api.derivws.com/trading/v1/options/ws/public");
   const finish=reason=>{
    if(done)return;done=true;clearTimeout(timer);try{ws.close(1000,"public market diagnostics complete");}catch{}
    const symbols=Array.isArray(got.symbols?.active_symbols)?got.symbols.active_symbols:[];
    const symbolOk=symbols.some(x=>x.symbol==="frxXAUUSD");
    const contractData=got.contracts?.contracts_for||got.contracts;
    const proposals=["c5","p5","c10","p10"].map(k=>got[k]?.proposal||got[k]);
    const proposalsOk=proposals.every(p=>p&&typeof p.id==="string"&&Number(p.ask_price)>0);
    const m1=Array.isArray(got.m1?.candles)?got.m1.candles:[];
    const m15=Array.isArray(got.m15?.candles)?got.m15.candles:[];
    const cutoff=Math.floor(Date.now()/900000)*900;
    const htf=m15.filter(c=>Number(c.epoch)<cutoff&&Number.isFinite(Number(c.close))).map(c=>Number(c.close));
    const marketOk=opened&&symbolOk&&!!contractData&&proposalsOk;
    let signal=null,why=!opened?reason:!symbolOk?"GOLD_SYMBOL_NOT_ACTIVE":!contractData?"CONTRACTS_FOR_UNAVAILABLE":!proposalsOk?"GOLD_CALL_PUT_PROPOSAL_UNAVAILABLE":m1.length<602?"INSUFFICIENT_M1_CANDLES":htf.length<50?"INSUFFICIENT_CLOSED_M15_CANDLES":"NO_SIGNAL";
    if(marketOk&&m1.length>=602&&htf.length>=50){
     try{const s=scanRollingV8(m1.map(c=>({time:Number(c.epoch),open:Number(c.open),high:Number(c.high),low:Number(c.low),close:Number(c.close)})),{htfCloses:htf.slice(-50),requireHtf:true,minContractDurationMinutes:5});
      why=s.ok?null:s.reason;if(s.ok)signal={scanner_direction:s.scannerDirection>0?"BUY":"SELL",execution_direction:s.executionDirection>0?"BUY":"SELL",contract_type:s.executionContract,duration_minutes:s.durationMinutes,target_atr:s.targetATR,vote_share:s.voteShare,tested:s.tested,timed_out:s.timedOut,signal_at:Date.now()};
     }catch{why="SCANNER_RUNTIME_ERROR";}
    }
    resolve({market_verified:marketOk,market_reason:marketOk?"GOLD_SYMBOL_AND_CALL_PUT_PROPOSALS_VERIFIED":why,candles_count:m1.length,htf_candles_count:htf.length,signal,strategy_reason:why,strategy_at:Date.now()});
   };
   const timer=setTimeout(()=>finish(opened?"PUBLIC_WS_DATA_TIMEOUT":"PUBLIC_WS_HANDSHAKE_TIMEOUT"),15000);
   ws.addEventListener("open",()=>{
    opened=true;const send=x=>ws.send(JSON.stringify(x));
    send({active_symbols:"brief",contract_type:["CALL","PUT"],req_id:ids.symbols});
    send({contracts_for:"frxXAUUSD",req_id:ids.contracts});
    send({ticks_history:"frxXAUUSD",count:602,end:"latest",style:"candles",granularity:60,req_id:ids.m1});
    send({ticks_history:"frxXAUUSD",count:51,end:"latest",style:"candles",granularity:900,req_id:ids.m15});
    for(const [k,type,duration] of [["c5","CALL",5],["p5","PUT",5],["c10","CALL",10],["p10","PUT",10]])
     send({proposal:1,amount:1,basis:"stake",contract_type:type,currency:"USD",duration,duration_unit:"m",underlying_symbol:"frxXAUUSD",req_id:ids[k]});
   });
   ws.addEventListener("message",e=>{let m;try{m=JSON.parse(e.data);}catch{return;}const id=Number(m?.req_id),key=Object.keys(ids).find(k=>ids[k]===id);if(!key)return;got[key]=m;if(Object.keys(ids).every(k=>got[k]!==undefined))finish("PUBLIC_WS_DIAGNOSTICS_COMPLETE");});
   ws.addEventListener("error",()=>finish(opened?"PUBLIC_WS_ERROR_AFTER_OPEN":"PUBLIC_WS_HANDSHAKE_ERROR"));
   ws.addEventListener("close",e=>{if(!done)finish("PUBLIC_WS_CLOSED_"+String(e.code||"UNKNOWN"));});
  });
 }
 async probeDeriv(){
  const pat=this.env.DERIV_PAT,app=this.env.DERIV_APP_ID;
  if(!pat||!app)return{authorized:false,connected:false,reason:"DERIV_CREDENTIALS_NOT_CONFIGURED"};
  const headers={Authorization:"Bearer "+pat,"Deriv-App-ID":String(app),Accept:"application/json"};
  let r;try{r=await fetch("https://api.derivws.com/trading/v1/options/accounts",{headers,signal:AbortSignal.timeout(12000)});}catch{return{authorized:false,connected:false,reason:"DERIV_REST_NETWORK_ERROR"};}
  if(!r.ok)return{authorized:false,connected:false,reason:r.status===401?"DERIV_PAT_OR_APP_ID_REJECTED":r.status===403?"DERIV_TOKEN_SCOPE_FORBIDDEN":r.status===429?"DERIV_RATE_LIMITED":"DERIV_ACCOUNTS_HTTP_"+r.status};
  let body;try{body=await r.json();}catch{return{authorized:false,connected:false,reason:"DERIV_INVALID_ACCOUNTS_RESPONSE"};}
  const raw=body?.data,accounts=Array.isArray(raw)?raw:Array.isArray(raw?.accounts)?raw.accounts:raw&&typeof raw==="object"?[raw]:[];
  const demo=accounts.find(a=>String(a?.account_type||"").toLowerCase()==="demo"&&a?.account_id);
  if(!demo)return{authorized:true,connected:false,reason:"NO_OPTIONS_DEMO_ACCOUNT"};
  const prev=await this.ctx.storage.get("ws_probe");
  if(prev?.at&&Date.now()-prev.at<60000){
   const fallback=Number(demo.balance);
   return{...prev,authorized:true,account:demo.account_id,currency:demo.currency||"USD",balance:prev.balance??(Number.isFinite(fallback)?fallback:null),ws_probe:{at:prev.at,connected:!!prev.connected,reason:prev.reason}};
  }
  let auth={connected:false,balance:null,reason:"OTP_NOT_ATTEMPTED"};
  try{
   const otp=await fetch("https://api.derivws.com/trading/v1/options/accounts/"+encodeURIComponent(demo.account_id)+"/otp",{method:"POST",headers,signal:AbortSignal.timeout(12000)});
   if(!otp.ok)auth.reason="OTP_HTTP_"+otp.status;
   else{const o=await otp.json(),url=o?.data?.url;if(typeof url==="string"&&url.startsWith("wss://api.derivws.com/trading/v1/options/ws/demo?"))auth=await this.testBalanceWs(url);else auth.reason="OTP_URL_INVALID";}
  }catch{auth.reason="OTP_OR_WS_RUNTIME_ERROR";}
  let market={market_verified:false,market_reason:"MARKET_HTTP_NOT_CHECKED",candles_count:0,htf_candles_count:0,signal:null,strategy_reason:"MARKET_HTTP_NOT_CHECKED"};
  try{
   const mr=await fetch("https://goldfinch-telegram-miniapp.vercel.app/api/deriv/market",{cache:"no-store",signal:AbortSignal.timeout(22000)});
   market=await mr.json();
  }catch{market.market_reason="MARKET_HTTP_FETCH_FAILED";market.strategy_reason="MARKET_HTTP_FETCH_FAILED";}
  const restBalance=Number(demo.balance);
  const p={at:Date.now(),authorized:true,connected:!!auth.connected,reason:auth.reason,account:demo.account_id,
   balance:auth.balance??(Number.isFinite(restBalance)?restBalance:null),currency:demo.currency||"USD",
   ws_probe:{at:Date.now(),connected:!!auth.connected,reason:auth.reason},
   market_verified:!!market.market_verified,market_reason:market.market_reason||null,candles_count:market.candles_count||0,
   htf_candles_count:market.htf_candles_count||0,signal:market.signal?{...market.signal,proposal_available:!!market.proposal_available_for_signal}:null,
   proposal_available_for_signal:!!market.proposal_available_for_signal,proposal_errors:market.proposal_errors||null,
   strategy_reason:market.strategy_reason||null,strategy_at:market.strategy_at||Date.now()};
  await this.ctx.storage.put("ws_probe",p);
  return p;
 }

}
export default{async fetch(request,env){
 const origin=request.headers.get("Origin")||"",allow=origin==="https://goldfinch-telegram-miniapp.vercel.app";
 const cors=allow?{"access-control-allow-origin":origin,"vary":"Origin","access-control-allow-methods":"GET, OPTIONS","access-control-allow-headers":"content-type"}:{};
 if(request.method==="OPTIONS")return new Response(null,{status:204,headers:cors});
 if(new URL(request.url).pathname!=="/health"||request.method!=="GET")return json({ok:false,error:"not_found"},404,cors);
 const stub=env.ENGINE.getByName("goldfinch-production"),response=await stub.fetch("https://engine.internal/health");
 return json(await response.json(),200,cors);
}};
