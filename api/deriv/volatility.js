const WS_URL="wss://api.derivws.com/trading/v1/options/ws/public";
const SYMBOL="R_10";
let cache={at:0,data:null};
function probe(){
 return new Promise(resolve=>{
  const ids={symbols:84001,contracts:84002,m1:84003,m15:84004},proposalIds={};
  for(const type of ["CALL","PUT"])for(let duration=5;duration<=10;duration++)
   proposalIds[type+"_"+duration]={type,duration,req_id:84100+Object.keys(proposalIds).length};
  const got={};let opened=false,done=false;
  const ws=new WebSocket(WS_URL);
  const timer=setTimeout(()=>finish(opened?"PUBLIC_WS_DATA_TIMEOUT":"PUBLIC_WS_HANDSHAKE_TIMEOUT"),18000);
  const finish=reason=>{
   if(done)return;done=true;clearTimeout(timer);try{ws.close()}catch{}
   const symbols=Array.isArray(got.symbols?.active_symbols)?got.symbols.active_symbols:[];
   const available=Array.isArray(got.contracts?.contracts_for?.available)?got.contracts.contracts_for.available:[];
   const calls=available.filter(x=>x.contract_type==="CALL");
   const puts=available.filter(x=>x.contract_type==="PUT");
   const m1=Array.isArray(got.m1?.candles)?got.m1.candles:[];
   const m15=Array.isArray(got.m15?.candles)?got.m15.candles:[];
   const checks={},errors={};
   for(const [key] of Object.entries(proposalIds)){
    const msg=got[key],p=msg?.proposal||msg;
    checks[key]=!!(p&&typeof p.id==="string"&&Number(p.ask_price)>0);
    if(msg?.error)errors[key]={code:msg.error.code,message:msg.error.message};
   }
   resolve({
    symbol:SYMBOL,websocket_opened:opened,reason,
    symbol_listed:symbols.some(x=>x.symbol===SYMBOL),
    active_symbol_count:symbols.length,
    contracts_for_count:available.length,
    call_contracts:calls.map(x=>({type:x.contract_type,category:x.contract_category,min:x.min_contract_duration,max:x.max_contract_duration,expiry:x.expiry_type})),
    put_contracts:puts.map(x=>({type:x.contract_type,category:x.contract_category,min:x.min_contract_duration,max:x.max_contract_duration,expiry:x.expiry_type})),
    candles_m1:m1.length,candles_m15:m15.length,
    latest_candle_epoch:m1.length?Number(m1[m1.length-1].epoch):null,
    proposal_checks:checks,proposal_errors:errors,
    any_proposal_available:Object.values(checks).some(Boolean),
    probed_at:Date.now()
   });
  };
  ws.addEventListener("open",()=>{
   opened=true;const send=x=>ws.send(JSON.stringify(x));
   send({active_symbols:"brief",req_id:ids.symbols});
   send({contracts_for:SYMBOL,req_id:ids.contracts});
   send({ticks_history:SYMBOL,count:1000,end:"latest",style:"candles",granularity:60,req_id:ids.m1});
   send({ticks_history:SYMBOL,count:51,end:"latest",style:"candles",granularity:900,req_id:ids.m15});
   for(const p of Object.values(proposalIds))send({proposal:1,amount:1,basis:"stake",contract_type:p.type,currency:"USD",duration:p.duration,duration_unit:"m",underlying_symbol:SYMBOL,req_id:p.req_id});
  });
  ws.addEventListener("message",e=>{
   let m;try{m=JSON.parse(e.data)}catch{return}
   const id=Number(m?.req_id);let key=Object.keys(ids).find(k=>ids[k]===id);
   if(!key)key=Object.keys(proposalIds).find(k=>proposalIds[k].req_id===id);
   if(key)got[key]=m;
   if(Object.keys(ids).every(k=>got[k])&&Object.keys(proposalIds).every(k=>got[k]))finish("DIAGNOSTICS_COMPLETE");
  });
  ws.addEventListener("error",()=>finish(opened?"PUBLIC_WS_ERROR":"PUBLIC_WS_HANDSHAKE_ERROR"));
  ws.addEventListener("close",e=>{if(!done)finish("PUBLIC_WS_CLOSED_"+String(e.code||"UNKNOWN"))});
 });
}
export default async function handler(req,res){
 if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false,error:"METHOD_NOT_ALLOWED"})}
 res.setHeader("Cache-Control","no-store, max-age=0");
 if(cache.data&&Date.now()-cache.at<30000)return res.status(200).json(cache.data);
 try{const data=await probe();cache={at:Date.now(),data};return res.status(data.reason==="DIAGNOSTICS_COMPLETE"?200:503).json(data)}
 catch(e){return res.status(503).json({symbol:SYMBOL,reason:"PROBE_FAILED",error:String(e?.message||"unknown")})}
}