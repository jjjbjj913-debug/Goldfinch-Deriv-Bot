const WS_URL = "wss://api.derivws.com/trading/v1/options/ws/public";
const TYPES = ["DIGITEVEN", "DIGITODD"];
const FALLBACK = ["R_10","R_25","R_50","R_75","R_100","1HZ10V","1HZ25V","1HZ50V","1HZ75V","1HZ100V"];
const MIN_STAKE = 0.35;
const MAX_STAKE = 5;
const LOOKBACK = 100;
const HOLDOUT = 800;
const MIN_PREDICTIONS = 200;
const SEGMENT_COUNT = 4;
const MIN_SEGMENT_PREDICTIONS = 30;
// Conservative one-sided Wilson bound; Bonferroni-adjusted for 20 side/market comparisons.
const CONFIDENCE_Z = 2.81;
const SAFETY_MARGIN = 0.02;

function wilsonLower(wins, n, z = CONFIDENCE_Z) {
  if (!n) return null;
  const p = wins / n, z2 = z * z;
  return (p + z2 / (2 * n) - z * Math.sqrt((p * (1 - p) + z2 / (4 * n)) / n)) /
    (1 + z2 / n);
}

function walkForward(digits, breakEven) {
  if (digits.length < LOOKBACK + HOLDOUT) {
    return { ok:false, reason:"INSUFFICIENT_WALK_FORWARD_HISTORY",
      required:LOOKBACK + HOLDOUT, received:digits.length };
  }
  const start = digits.length - HOLDOUT;
  const stats = { EVEN:{n:0,w:0,segments:[]}, ODD:{n:0,w:0,segments:[]} };
  const segmentLength = HOLDOUT / SEGMENT_COUNT;
  for (let i = start; i < digits.length; i++) {
    let even = 0;
    for (let j = i - LOOKBACK; j < i; j++) if (digits[j] % 2 === 0) even++;
    const predicted = even * 2 === LOOKBACK ? null : even * 2 > LOOKBACK ? "EVEN" : "ODD";
    if (!predicted) continue;
    const hit = (digits[i] % 2 === 0) === (predicted === "EVEN");
    const segmentIndex = Math.floor((i - start) / segmentLength);
    const x = stats[predicted];
    x.n++;
    if (hit) x.w++;
    if (!x.segments[segmentIndex]) x.segments[segmentIndex] = {n:0,w:0};
    x.segments[segmentIndex].n++;
    if (hit) x.segments[segmentIndex].w++;
  }
  const currentEven = digits.slice(-LOOKBACK).filter(d => d % 2 === 0).length;
  const currentSide = currentEven * 2 === LOOKBACK ? null : currentEven * 2 > LOOKBACK ? "EVEN" : "ODD";
  const result = {};
  for (const side of ["EVEN","ODD"]) {
    const x = stats[side], rate = x.n ? x.w / x.n : null;
    const lower = wilsonLower(x.w, x.n), be = breakEven[side];
    const segments = Array.from({length:SEGMENT_COUNT},(_,index)=>{
      const part=x.segments[index]||{n:0,w:0}, hitRate=part.n?part.w/part.n:null;
      return {window:index+1,virtual_predictions:part.n,virtual_wins:part.w,
        hit_rate_pct:hitRate===null?null:Number((hitRate*100).toFixed(2)),
        eligible:part.n>=MIN_SEGMENT_PREDICTIONS&&hitRate!==null&&hitRate>be};
    });
    result[side] = {
      virtual_predictions:x.n, virtual_wins:x.w, virtual_losses:x.n-x.w,
      segments, consistent:segments.every(part=>part.eligible),
      hit_rate_pct:rate===null?null:Number((rate*100).toFixed(2)),
      conservative_lower_bound_pct:lower===null?null:Number((lower*100).toFixed(2)),
      break_even_pct:be===null?null:Number((be*100).toFixed(2)),
      required_lower_bound_pct:be===null?null:Number(((be+SAFETY_MARGIN)*100).toFixed(2)),
      eligible:x.n>=MIN_PREDICTIONS && be!==null && lower>be+SAFETY_MARGIN && segments.every(part=>part.eligible)
    };
  }
  const ok = Boolean(currentSide && result[currentSide].eligible);
  return {
    ok, reason:ok?"WALK_FORWARD_EDGE_VALIDATED":"NO_VALIDATED_WALK_FORWARD_EDGE",
    side:ok?currentSide:null, current_side:currentSide,
    lookback:LOOKBACK, holdout:HOLDOUT, segment_count:SEGMENT_COUNT, min_segment_predictions:MIN_SEGMENT_PREDICTIONS,
    confidence:"conservative one-sided Wilson bound, z=2.81 (Bonferroni-adjusted for 20 comparisons)",
    safety_margin_pct:SAFETY_MARGIN*100, even:result.EVEN, odd:result.ODD
  };
}

const symbolOf = x => String(x?.underlying_symbol || x?.symbol || "");
const nameOf = x => String(x?.underlying_symbol_name || x?.display_name || symbolOf(x));
const isVolatility = x => /volatility/i.test(nameOf(x)) ||
  /^R_\d+$/.test(symbolOf(x)) || /^1HZ\d+V$/.test(symbolOf(x));
const isGold = x => /^frxXAUUSD$/i.test(symbolOf(x));
const isSupportedMarket = x => isVolatility(x) || isGold(x);

export function effectivePipSize(activePipSize, historyPrecision) {
  const active = Number(activePipSize);
  if (Number.isFinite(active) && active > 0) return active;
  const precision = Number(historyPrecision);
  if (!Number.isInteger(precision) || precision < 0 || precision > 10) return null;
  return 10 ** -precision;
}

export function finalDigit(price, pipSize) {
  const value = Number(price), pip = Number(pipSize);
  if (!Number.isFinite(value) || !Number.isFinite(pip) || pip <= 0) return null;
  const pipUnits = Math.round(value / pip);
  if (!Number.isSafeInteger(pipUnits)) return null;
  return Math.abs(pipUnits) % 10;
}

function scan(stake) {
  return new Promise(resolve => {
    const ws = new WebSocket(WS_URL), rows = new Map(), requests = new Map();
    let opened = false, done = false, nextId = 97000;
    const send = (payload, key) => {
      const id = ++nextId;
      requests.set(id, key);
      ws.send(JSON.stringify({...payload, req_id:id}));
    };
    const finish = reason => {
      if (done) return;
      done = true; clearTimeout(timer);
      try { ws.close(1000, "market scan complete"); } catch {}
      const markets = [...rows.values()].map(row => {
        const digits = row.digits || [], n = digits.length;
        const even = digits.filter(d => d % 2 === 0).length;
        const odd = n - even, p = n ? even / n : 0.5;
        const z = n ? Math.abs(p - 0.5) / Math.sqrt(0.25 / n) : 0;
        const strength = n ? Math.min(100, Math.round(z * 12.5)) : 0;
        const side = even === odd ? "NEUTRAL" : even > odd ? "EVEN" : "ODD";
        const q = row.quotes || {};
        const breakEven = {
          EVEN:q.EVEN?.available&&q.EVEN.break_even_win_rate_pct!=null?q.EVEN.break_even_win_rate_pct/100:null,
          ODD:q.ODD?.available&&q.ODD.break_even_win_rate_pct!=null?q.ODD.break_even_win_rate_pct/100:null
        };
        const validation = walkForward(digits, breakEven);
        const valid = Object.values(q).filter(x => x.available);
        const best = valid.sort((a,b)=>b.net_return_pct-a.net_return_pct)[0] || null;
        return {...row, sample_size:n, even_count:even, odd_count:odd,
          even_pct:n?Number((even/n*100).toFixed(2)):null,
          odd_pct:n?Number((odd/n*100).toFixed(2)):null,
          deviation_z:Number(z.toFixed(2)), signal_side:side, signal_strength:strength,
          best_quote:best, walk_forward:validation, digits:undefined};
      }).sort((a,b)=>b.signal_strength-a.signal_strength || a.symbol.localeCompare(b.symbol));
      resolve({
        ok:reason==="SCAN_COMPLETE" && markets.length>0,
        mode:"READ_ONLY_ALL_VOLATILITY_MARKET_SCAN", currency:"USD",
        stake, duration:1, duration_unit:"t", reason, scanned:markets.length,
        eligible:markets.filter(x=>x.even_available||x.odd_available).length,
        markets, scanned_at:Date.now(),
        ranking_basis:"Recent frequency deviation is display-only. Entries require a virtual walk-forward test: 200 held-out ticks, each prediction uses only the prior 100 ticks, 800 held-out ticks are split into four chronological windows, at least 200 virtual predictions and 30 per window are required, every window must beat break-even, and the conservative Wilson lower bound must exceed the actual stake's quoted break-even by 2 percentage points.",
        warning:"Virtual results are historical diagnostics, not proof of a future edge. No qualifying signal means no trade."
      });
    };
    const timer = setTimeout(()=>finish(opened?"SCAN_TIMEOUT":"PUBLIC_WS_HANDSHAKE_TIMEOUT"),28000);
    ws.addEventListener("open",()=>{opened=true;send({active_symbols:"brief"},"symbols");});
    ws.addEventListener("message",event=>{
      let msg; try{msg=JSON.parse(event.data)}catch{return;}
      const id=Number(msg?.req_id), key=requests.get(id);
      if(!key)return;
      requests.delete(id);
      if(key==="symbols"){
        const active=Array.isArray(msg.active_symbols)?msg.active_symbols:[];
        const symbols=active.filter(isSupportedMarket).map(x=>({
          symbol:symbolOf(x),name:isGold(x)?"Gold / US Dollar (XAUUSD)":nameOf(x),
          asset_class:isGold(x)?"commodity":"synthetic_index",
          pip_size:Number(x.pip_size??x.pip)||null
        })).filter(x=>x.symbol);
        const selected=symbols.length?symbols:FALLBACK.map(symbol=>({symbol,name:symbol,pip_size:null}));
        for(const s of selected){
          rows.set(s.symbol,{...s,contracts_checked:false,even_available:false,odd_available:false,quotes:{},errors:[],digits:[]});
          send({ticks_history:s.symbol,count:1500,end:"latest",style:"ticks"},"ticks:"+s.symbol);
          send({contracts_for:s.symbol},"contracts:"+s.symbol);
        }
      } else if(key.startsWith("ticks:")){
        const symbol=key.slice(6), row=rows.get(symbol);
        if(row&&!msg.error){
          const prices=msg?.history?.prices||[];
          const pipSize=effectivePipSize(row.pip_size,msg.pip_size);
          row.pip_size=pipSize;
          if(!row.pip_size){
            row.errors.push({stage:"ticks_history",message:"PIP_SIZE_MISSING"});
            row.digits=[];
          } else {
            const converted=prices.map(v=>finalDigit(v,row.pip_size));
            if(converted.some(v=>v===null)){
              row.errors.push({stage:"ticks_history",message:"INVALID_TICK_PRECISION"});
              row.digits=[];
            } else row.digits=converted;
          }
        } else if(row&&msg.error) row.errors.push({stage:"ticks_history",message:msg.error.message});
      } else if(key.startsWith("contracts:")){
        const symbol=key.slice(10), row=rows.get(symbol); if(!row)return;
        row.contracts_checked=true;
        const available=msg?.contracts_for?.available||[];
        for(const type of TYPES){
          const found=available.some(x=>x.contract_type===type);
          const side=type==="DIGITEVEN"?"EVEN":"ODD";
          row[side.toLowerCase()+"_available"]=found;
          if(found)send({proposal:1,amount:stake,basis:"stake",contract_type:type,currency:"USD",duration:1,duration_unit:"t",underlying_symbol:symbol},"quote:"+symbol+":"+side);
        }
        if(msg.error)row.errors.push({stage:"contracts_for",message:msg.error.message});
      } else if(key.startsWith("quote:")){
        const [,symbol,side]=key.split(":"), row=rows.get(symbol); if(!row)return;
        if(msg.error)row.quotes[side]={available:false,error:msg.error.code,message:msg.error.message};
        else{
          const p=msg.proposal||{}, ask=Number(p.ask_price), payout=Number(p.payout), profit=payout-ask;
          row.quotes[side]={available:typeof p.id==="string"&&ask>0&&payout>ask,
            ask_price:Number.isFinite(ask)?ask:null,payout:Number.isFinite(payout)?payout:null,
            net_profit:Number.isFinite(profit)?Number(profit.toFixed(4)):null,
            net_return_pct:ask>0?Number((profit/ask*100).toFixed(2)):null,
            break_even_win_rate_pct:payout>0?Number((ask/payout*100).toFixed(2)):null};
        }
      }
      if(opened&&requests.size===0&&rows.size>0)finish("SCAN_COMPLETE");
    });
    ws.addEventListener("error",()=>finish(opened?"PUBLIC_WS_ERROR":"PUBLIC_WS_HANDSHAKE_ERROR"));
    ws.addEventListener("close",e=>{if(!done)finish("PUBLIC_WS_CLOSED_"+String(e.code||"UNKNOWN"))});
  });
}

export default async function handler(req,res){
  if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false,reason:"METHOD_NOT_ALLOWED"});}
  res.setHeader("Cache-Control","no-store, max-age=0");
  const requested=Number(req.query?.stake??1);
  if(!Number.isFinite(requested)||requested<MIN_STAKE||requested>MAX_STAKE){
    return res.status(400).json({ok:false,reason:"INVALID_STAKE"});
  }
  try{
    const result=await scan(requested);
    return res.status(result.ok?200:503).json(result);
  }catch(error){
    return res.status(503).json({ok:false,reason:"DIGIT_SCAN_FAILED",error:String(error?.message||"unknown")});
  }
}