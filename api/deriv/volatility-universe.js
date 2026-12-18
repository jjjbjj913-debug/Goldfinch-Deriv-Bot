const WS_URL="wss://api.derivws.com/trading/v1/options/ws/public";
export default async function handler(req,res){
 if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false,error:"method_not_allowed"});}
 res.setHeader("Cache-Control","no-store, max-age=0");
 const ws=new WebSocket(WS_URL);let done=false;
 const finish=(status,data)=>{if(done)return;done=true;clearTimeout(timer);try{ws.close()}catch{};res.status(status).json(data)};
 const timer=setTimeout(()=>finish(503,{ok:false,reason:"SYMBOL_DISCOVERY_TIMEOUT"}),12000);
 ws.addEventListener("open",()=>ws.send(JSON.stringify({active_symbols:"brief",req_id:85001})));
 ws.addEventListener("message",e=>{
  let m;try{m=JSON.parse(e.data)}catch{return}
  if(Number(m?.req_id)!==85001)return;
  if(m.error)return finish(502,{ok:false,reason:"DERIV_SYMBOL_DISCOVERY_ERROR",error:m.error.message});
  const all=Array.isArray(m.active_symbols)?m.active_symbols:[];
  const volatility=all.filter(x=>/volatility/i.test(String(x.display_name||""))||/^R_(10|25|50|75|100)$/.test(String(x.symbol||""))||/^1HZ(10|25|50|75|100)V$/.test(String(x.symbol||"")));
  finish(200,{ok:true,source:"Deriv active_symbols",total_active_symbols:all.length,sample_symbols:all.slice(0,30).map(x=>({symbol:x.symbol,name:x.display_name,market:x.market,submarket:x.submarket})),volatility_indices:volatility.map(x=>({symbol:x.symbol,name:x.display_name||x.symbol,market:x.market,submarket:x.submarket,exchange_is_open:x.exchange_is_open, symbol_type:x.symbol_type})),note:"Availability and contract eligibility must be verified per symbol before trading."});
 });
 ws.addEventListener("error",()=>finish(503,{ok:false,reason:"PUBLIC_WS_ERROR"}));
 ws.addEventListener("close",()=>{if(!done)finish(503,{ok:false,reason:"PUBLIC_WS_CLOSED"})});
}