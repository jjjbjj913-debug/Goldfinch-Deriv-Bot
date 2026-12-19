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
  let volatility=all.filter(x=>/volatility/i.test(String(x.display_name||""))||/^R_(10|25|50|75|100)$/.test(String(x.symbol||""))||/^1HZ(10|25|50|75|100)V$/.test(String(x.symbol||""))||/^frxXAUUSD$/i.test(String(x.symbol||"")));
  let fallback_used=false;
  if(!volatility.length){
   fallback_used=true;
   volatility=["R_10","R_25","R_50","R_75","R_100","1HZ10V","1HZ25V","1HZ50V","1HZ75V","1HZ100V"].map(symbol=>({symbol,display_name:symbol.startsWith("1HZ")?"Volatility "+symbol.slice(3,-1)+" (1s)":"Volatility "+symbol.slice(2)}));
  }
  finish(200,{ok:true,source:"Deriv active_symbols",total_active_symbols:all.length,fallback_used,volatility_indices:volatility.map(x=>({symbol:x.symbol,name:/^frxXAUUSD$/i.test(String(x.symbol||""))?"Gold / US Dollar (XAUUSD)":x.display_name||x.symbol,asset_class:/^frxXAUUSD$/i.test(String(x.symbol||""))?"commodity":"synthetic_index",market:x.market||"synthetic_index",submarket:x.submarket||"random_index",exchange_is_open:x.exchange_is_open,symbol_type:x.symbol_type})),note:"Candidate symbols are populated when Deriv omits symbol metadata; verify current contract eligibility with the Digit scanner before any demo session."});
 });
 ws.addEventListener("error",()=>finish(503,{ok:false,reason:"PUBLIC_WS_ERROR"}));
 ws.addEventListener("close",()=>{if(!done)finish(503,{ok:false,reason:"PUBLIC_WS_CLOSED"})});
}