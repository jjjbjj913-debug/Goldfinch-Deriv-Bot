const WS_URL = "wss://api.derivws.com/trading/v1/options/ws/public";
const MARKETS = /^(R_(10|25|50|75|100)|1HZ(10|25|50|75|100)V|frxXAUUSD)$/;
const Z = 3.5, MARGIN = 0.02, HOLDOUT = 800, WINDOWS = 4, LOOKBACK = 20;
const lowerBound = (w,n) => {
  if (!n) return 0;
  const p=w/n,z2=Z*Z;
  return (p+z2/(2*n)-Z*Math.sqrt((p*(1-p)+z2/(4*n))/n))/(1+z2/n);
};
function evaluate(outcomes, be) {
  const n=outcomes.length, wins=outcomes.filter(Boolean).length, windows=[];
  for(let k=0;k<WINDOWS;k++){
    const part=outcomes.slice(Math.floor(k*n/WINDOWS),Math.floor((k+1)*n/WINDOWS));
    const w=part.filter(Boolean).length, rate=part.length?w/part.length:0;
    windows.push({window:k+1,n:part.length,wins:w,rate_pct:+(rate*100).toFixed(2),passed:part.length>=40&&lowerBound(w,part.length)>be+MARGIN});
  }
  const lb=lowerBound(wins,n);
  return {n,wins,hit_rate_pct:+(wins/n*100).toFixed(2),lower_bound_pct:+(lb*100).toFixed(2),break_even_pct:+(be*100).toFixed(2),windows,ok:n>=200&&lb>be+MARGIN&&windows.every(x=>x.passed)};
}
function digit(x){const s=String(x);const m=s.match(/(\d)$/);return m?Number(m[1]):null;}
function scanDigits(ticks, quotes) {
  const digits=ticks.map(digit), results=[];
  for(const type of ["DIGITOVER","DIGITUNDER","DIGITDIFF"]){
    for(let barrier=0;barrier<=9;barrier++){
      const q=quotes[type+":"+barrier]; if(!q)continue;
      const be=q.ask/q.payout; if(!(be>0&&be<1))continue;
      const outcomes=digits.slice(-HOLDOUT).map(d=>d!==null&&(type==="DIGITOVER"?d>barrier:type==="DIGITUNDER"?d<barrier:d!==barrier));
      const v=evaluate(outcomes,be);
      if(v.ok)results.push({contract_type:type,barrier,break_even_pct:+(be*100).toFixed(2),...v,score:v.lower_bound_pct-be*100});
    }
  }
  return results.sort((a,b)=>b.score-a.score);
}
function scanRiseFall(ticks, quotes) {
  const values=ticks.map(Number), outcomes={CALL:[],PUT:[]};
  for(let i=Math.max(LOOKBACK,values.length-HOLDOUT);i<values.length;i++){
    const before=values[i-LOOKBACK], now=values[i-1], next=values[i];
    if(!Number.isFinite(before)||!Number.isFinite(now)||!Number.isFinite(next)||now===before||next===now)continue;
    const side=now>before?"CALL":"PUT";
    outcomes[side].push(side==="CALL"?next>now:next<now);
  }
  return ["CALL","PUT"].map(type=>{
    const q=quotes[type];if(!q)return null;
    const be=q.ask/q.payout;if(!(be>0&&be<1))return null;
    const v=evaluate(outcomes[type],be);
    return {...v,contract_type:type,break_even_pct:+(be*100).toFixed(2),score:v.lower_bound_pct-be*100};
  }).filter(x=>x&&x.ok).sort((a,b)=>b.score-a.score);
}
function connectScan(market, stake) {
 return new Promise((resolve,reject)=>{
  const ws=new WebSocket(WS_URL), got={}, quotes={}, tickId=81001, symbolsId=81000, ids=[];
  let done=false, opened=false;
  const finish=(err,value)=>{if(done)return;done=true;clearTimeout(timer);try{ws.close(1000,"scan complete");}catch{}err?reject(err):resolve(value);};
  const timer=setTimeout(()=>finish(Error("CONTRACT_SCAN_TIMEOUT")),18000);
  ws.addEventListener("open",()=>{
   opened=true;
   ws.send(JSON.stringify({active_symbols:"brief",req_id:symbolsId}));\n   ws.send(JSON.stringify({ticks_history:market,count:1000,end:"latest",style:"ticks",req_id:tickId}));
  });
  ws.addEventListener("message",e=>{
   let m;try{m=JSON.parse(e.data);}catch{return;}
   if(m.error && Number(m.req_id)!==tickId && Number(m.req_id)!==symbolsId){got.quoteErrors=got.quoteErrors||{};got.quoteErrors[String(m.req_id)]={code:String(m.error.code||"API_ERROR"),message:String(m.error.message||"")};got.received=(got.received||0)+1;if(got.expected&&got.received===got.expected){const digitRows=market==="frxXAUUSD"?[]:scanDigits(got.ticks,quotes,got.pipSize);const riseRows=scanRiseFall(got.ticks,quotes);const choices=[...digitRows,...riseRows].sort((a,b)=>b.score-a.score);finish(null,{ok:true,market,tick_count:got.ticks.length,selected:choices[0]||null,candidates:choices.slice(0,12),quote_errors:got.quoteErrors,quote_errors:got.quoteErrors||{},reason:choices.length?"VALIDATED_CONTRACT_FOUND":"NO_CONTRACT_PASSED_VALIDATION"});}return;}
   if(Number(m.req_id)===tickId){
    const ticks=m.history?.prices||[];
    if(ticks.length<900)return finish(Error("INSUFFICIENT_TICK_HISTORY"));
    const types=market==="frxXAUUSD"?["CALL","PUT"]:["CALL","PUT",...["DIGITOVER","DIGITUNDER","DIGITDIFF"].flatMap(t=>Array.from({length:10},(_,b)=>t+":"+b))];
    types.forEach((item,i)=>{
      const [type,barrier]=item.split(":");
      const req=81100+i;ids.push(req);
      ws.send(JSON.stringify({proposal:1,amount:stake,basis:"stake",contract_type:type,...(barrier===undefined?{}:{barrier}),currency:"USD",duration:1,duration_unit:"t",underlying_symbol:market,req_id:req}));
    });
    got.expected=ids.length;
   } else if(ids.includes(Number(m.req_id))){
    const type=ids.indexOf(Number(m.req_id));
    const index=type;
    const label=market==="frxXAUUSD"?["CALL","PUT"][index]:index<2?["CALL","PUT"][index]:["DIGITOVER","DIGITUNDER","DIGITDIFF"][Math.floor((index-2)/10)]+":"+(index-2)%10;
    const p=m.proposal;
    if(p&&Number(p.ask_price)>0&&Number(p.payout)>0)quotes[label]={ask:Number(p.ask_price),payout:Number(p.payout)};
    got.received=(got.received||0)+1;
    if(got.received===got.expected){
      const digitRows=market==="frxXAUUSD"?[]:scanDigits(got.ticks,quotes);
      const riseRows=scanRiseFall(got.ticks,quotes);
      const choices=[...digitRows,...riseRows];
      choices.sort((a,b)=>b.score-a.score);
      finish(null,{ok:true,market,tick_count:got.ticks.length,selected:choices[0]||null,candidates:choices.slice(0,12),reason:choices.length?"VALIDATED_CONTRACT_FOUND":"NO_CONTRACT_PASSED_VALIDATION"});
    }
   }
  });
  ws.addEventListener("error",()=>finish(Error(opened?"DERIV_WS_ERROR":"DERIV_WS_HANDSHAKE_ERROR")));
  ws.addEventListener("close",()=>{if(!done)finish(Error("DERIV_WS_CLOSED"));});
 });
}
export default async function handler(req,res){
 if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false,reason:"METHOD_NOT_ALLOWED"});}
 const market=String(req.query.market||"R_10"),stake=Number(req.query.stake||1);
 if(!MARKETS.test(market)||!Number.isFinite(stake)||stake<0.35||stake>5)return res.status(400).json({ok:false,reason:"INVALID_SCAN_CONFIG"});
 try{const result=await connectScan(market,stake);return res.status(200).setHeader("Cache-Control","no-store").json(result);}
 catch(e){return res.status(503).setHeader("Cache-Control","no-store").json({ok:false,reason:String(e?.message||"SCAN_FAILED")});}
}
