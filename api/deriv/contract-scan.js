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
  return {n,wins,hit_rate_pct:n?+(wins/n*100).toFixed(2):0,lower_bound_pct:+(lb*100).toFixed(2),
    break_even_pct:+(be*100).toFixed(2),windows,ok:n>=200&&lb>be+MARGIN&&windows.every(x=>x.passed)};
}
function finalDigit(price,pip){
  const value=Number(price),precision=Number(pip);
  if(!Number.isFinite(value)||!Number.isFinite(precision)||precision<0)return null;
  // Deriv pip_size is the number of decimal places, not a price increment.
  const decimals=Number.isInteger(precision)&&precision<=10?precision:
    precision>0&&precision<1?Math.round(-Math.log10(precision)):NaN;
  if(!Number.isInteger(decimals)||decimals<0||decimals>10)return null;
  const fixed=value.toFixed(decimals);
  const digits=fixed.replace(/\\D/g,"");
  return digits.length?Number(digits.at(-1)):null;
}
function scanDigits(ticks,quotes,pip){
  const digits=ticks.map(x=>finalDigit(x,pip)),valid=digits.filter(x=>x!==null),counts=Array(10).fill(0);
  for(const d of valid)counts[d]++;
  // Fail closed on a bad precision field or malformed/degenerate digit history.
  if(valid.length<900||counts.filter(x=>x>0).length<9||Math.max(...counts)/valid.length>0.25)return [];
  const rows=[];
  for(const type of ["DIGITOVER","DIGITUNDER","DIGITDIFF"])for(let barrier=0;barrier<=9;barrier++){
    if(type==="DIGITOVER"&&barrier>8)continue;
    if(type==="DIGITUNDER"&&barrier<1)continue;
    const q=quotes[type+":"+barrier];if(!q)continue;
    const be=q.ask/q.payout;if(!(be>0&&be<1))continue;
    const outcomes=digits.slice(-HOLDOUT).map(d=>d!==null&&(type==="DIGITOVER"?d>barrier:type==="DIGITUNDER"?d<barrier:d!==barrier));
    const v=evaluate(outcomes,be);
    if(v.ok)rows.push({contract_type:type,barrier,...v,score:v.lower_bound_pct-v.break_even_pct});
  }
  return rows.sort((a,b)=>b.score-a.score);
}
function scanRiseFall(ticks,quotes,market){
  const values=ticks.map(Number),outcomes={CALL:[],PUT:[]};
  for(let i=Math.max(LOOKBACK,values.length-HOLDOUT);i<values.length;i++){
    const before=values[i-LOOKBACK],now=values[i-1],next=values[i];
    if(!Number.isFinite(before)||!Number.isFinite(now)||!Number.isFinite(next)||now===before||next===now)continue;
    const side=now>before?"CALL":"PUT";
    outcomes[side].push(side==="CALL"?next>now:next<now);
  }
  return ["CALL","PUT"].map(type=>{
    const q=quotes[type];if(!q)return null;
    const be=q.ask/q.payout;if(!(be>0&&be<1))return null;
    const v=evaluate(outcomes[type],be);
    return {...v,contract_type:type,duration:market==="frxXAUUSD"?5:1,duration_unit:market==="frxXAUUSD"?"m":"t",score:v.lower_bound_pct-v.break_even_pct};
  }).filter(x=>x&&x.ok).sort((a,b)=>b.score-a.score);
}
function connectScan(market,stake){
 return new Promise((resolve,reject)=>{
  const ws=new WebSocket(WS_URL),got={},quotes={},ids=[];
  const tickId=81001,symbolsId=81000;let done=false,opened=false;
  const finish=(err,value)=>{if(done)return;done=true;clearTimeout(timer);try{ws.close(1000,"scan complete");}catch{}err?reject(err):resolve(value);};
  const complete=()=>{
    const digits=market==="frxXAUUSD"?[]:scanDigits(got.ticks,quotes,got.pipSize);
    const rise=scanRiseFall(got.ticks,quotes,market),choices=[...digits,...rise].sort((a,b)=>b.score-a.score);
    const sample=market==="frxXAUUSD"?[]:got.ticks.slice(-HOLDOUT).map(x=>finalDigit(x,got.pipSize));
    const distribution=Array(10).fill(0);for(const d of sample)if(d!==null)distribution[d]++;
    finish(null,{ok:true,market,tick_count:got.ticks.length,pip_size:got.pipSize,digit_distribution:distribution,
      selected:choices[0]||null,candidates:choices.slice(0,12),quote_errors:got.quoteErrors||{},
      reason:choices.length?"VALIDATED_CONTRACT_FOUND":"NO_CONTRACT_PASSED_VALIDATION"});
  };
  const startQuotes=()=>{
    if(got.quotesStarted||!got.ticks||!got.symbolsReceived)return;
    got.quotesStarted=true;
    if(market!=="frxXAUUSD"&&!(got.pipSize>0))return finish(Error("MARKET_PIP_SIZE_MISSING"));
    const digitItems=market==="frxXAUUSD"?[]:[
      ...Array.from({length:9},(_,b)=>"DIGITOVER:"+b),
      ...Array.from({length:9},(_,i)=>"DIGITUNDER:"+(i+1)),
      ...Array.from({length:10},(_,b)=>"DIGITDIFF:"+b)
    ];
    const types=["CALL","PUT",...digitItems];
    got.labels={};
    types.forEach((item,i)=>{const req=81100+i;ids.push(req);got.labels[req]=item;});
    got.expected=ids.length;
    types.forEach((item,i)=>{
      const [type,barrier]=item.split(":"),req=ids[i];
      setTimeout(()=>{if(!done&&ws.readyState===WebSocket.OPEN)ws.send(JSON.stringify({proposal:1,amount:stake,basis:"stake",contract_type:type,...(barrier===undefined?{}:{barrier}),
        currency:"USD",duration:market==="frxXAUUSD"?5:1,duration_unit:market==="frxXAUUSD"?"m":"t",underlying_symbol:market,req_id:req}));},i*120);
    });
  };
  const timer=setTimeout(()=>{if(got.quotesStarted&&got.ticks){got.quoteTimeout=true;complete();}else finish(Error("CONTRACT_SCAN_TIMEOUT"));},12000);
  ws.addEventListener("open",()=>{
    opened=true;
    ws.send(JSON.stringify({active_symbols:"brief",req_id:symbolsId}));
    ws.send(JSON.stringify(market==="frxXAUUSD"?{ticks_history:market,count:500,end:"latest",style:"candles",granularity:300,req_id:tickId}:{ticks_history:market,count:1000,end:"latest",style:"ticks",req_id:tickId}));
  });
  ws.addEventListener("message",e=>{
    let m;try{m=JSON.parse(e.data);}catch{return;}
    const id=Number(m.req_id);
    if(m.error){
      if(id===tickId)return finish(Error("DERIV_"+String(m.error.code||"TICK_HISTORY_ERROR")+":"+String(m.error.message||"")));
      if(id===symbolsId){got.symbolsReceived=true;got.pipSize=Number(m.pip_size)||null;got.quoteErrors={SYMBOLS:{code:String(m.error.code||"API_ERROR"),message:String(m.error.message||"")}};startQuotes();return;}
      if(ids.includes(id)){
        got.quoteErrors=got.quoteErrors||{};got.quoteErrors[id]={code:String(m.error.code||"API_ERROR"),message:String(m.error.message||"")};
        got.received=(got.received||0)+1;if(got.received===got.expected)complete();return;
      }
      return;
    }
    if(id===symbolsId){
      const found=(m.active_symbols||[]).find(x=>x.symbol===market);
      got.pipSize=Number(found?.pip_size??found?.pip)||Number(m.pip_size)||null;got.symbolsReceived=true;startQuotes();return;
    }
    if(id===tickId){
      got.ticks=market==="frxXAUUSD"?(m.candles||[]).map(x=>Number(x.close)):m.history?.prices||[];
      if(got.ticks.length<(market==="frxXAUUSD"?200:900))return finish(Error("INSUFFICIENT_TICK_HISTORY:"+got.ticks.length+":"+Object.keys(m).join(",")));
      got.pipSize=got.pipSize||Number(m.pip_size)||null;startQuotes();return;
    }
    if(ids.includes(id)){
      const label=got.labels[id];
      const p=m.proposal;
      if(p&&Number(p.ask_price)>0&&Number(p.payout)>0)quotes[label]={ask:Number(p.ask_price),payout:Number(p.payout)};
      got.received=(got.received||0)+1;if(got.received===got.expected)complete();
    }
  });
  ws.addEventListener("error",e=>finish(Error((opened?"DERIV_WS_ERROR":"DERIV_WS_HANDSHAKE_ERROR")+":"+String(e?.message||e?.error?.message||"NO_EVENT_DETAIL"))));
  ws.addEventListener("close",e=>{if(!done)finish(Error("DERIV_WS_CLOSED:"+String(e?.code||"UNKNOWN")+":"+String(e?.reason||"")));});
 });
}
export default async function handler(req,res){
 if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false,reason:"METHOD_NOT_ALLOWED"});}
 const market=String(req.query.market||"R_10"),stake=Number(req.query.stake||1);
 if(!MARKETS.test(market)||!Number.isFinite(stake)||stake<0.35||stake>5)return res.status(400).json({ok:false,reason:"INVALID_SCAN_CONFIG"});
 try{const result=await connectScan(market,stake);return res.status(200).setHeader("Cache-Control","no-store").json(result);}
 catch(e){return res.status(503).setHeader("Cache-Control","no-store").json({ok:false,reason:String(e?.message||"SCAN_FAILED")});}
}
