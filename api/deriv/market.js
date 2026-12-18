import { scanRollingV8 } from "../../strategy/rolling-v8.js";
const WS_URL="wss://api.derivws.com/trading/v1/options/ws/public",GOLD="frxXAUUSD";let cache={at:0,data:null};
function fetchMarket(){return new Promise(resolve=>{
 const ids={symbols:73001,contracts:73002,m1:73003,m15:73004},proposalIds={},got={};let opened=false,done=false;
 for(const type of ["CALL","PUT"])for(let duration=5;duration<=10;duration++)proposalIds[type+"_"+duration]={type,duration,req_id:73100+Object.keys(proposalIds).length};
 const ws=new WebSocket(WS_URL),timer=setTimeout(()=>finish(opened?"PUBLIC_WS_DATA_TIMEOUT":"PUBLIC_WS_HANDSHAKE_TIMEOUT"),18000);
 const finish=reason=>{
  if(done)return;done=true;clearTimeout(timer);try{ws.close();}catch{}
  const symbols=Array.isArray(got.symbols?.active_symbols)?got.symbols.active_symbols:[];
  const available=Array.isArray(got.contracts?.contracts_for?.available)?got.contracts.contracts_for.available:Array.isArray(got.contracts?.available)?got.contracts.available:[];
  const findIntraday=t=>available.find(x=>x.contract_type===t&&x.contract_category==="callput"&&x.min_contract_duration==="5m"&&x.expiry_type==="intraday");
  const callContract=findIntraday("CALL"),putContract=findIntraday("PUT");
  const m1=Array.isArray(got.m1?.candles)?got.m1.candles:[],m15=Array.isArray(got.m15?.candles)?got.m15.candles:[];
  const cutoff=Math.floor(Date.now()/900000)*900,htf=m15.filter(c=>Number(c.epoch)<cutoff&&Number.isFinite(Number(c.close))).map(c=>Number(c.close))¶»§q«^