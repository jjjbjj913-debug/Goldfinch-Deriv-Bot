const WS_URL = "wss://api.derivws.com/trading/v1/options/ws/public";
const TYPES = ["DIGITEVEN", "DIGITODD"];
const FALLBACK = ["R_10","R_25","R_50","R_75","R_100","1HZ10V","1HZ25V","1HZ50V","1HZ75V","1HZ100V"];
const isVolatility = x => /volatility/i.test(String(x.display_name || "")) ||
  /^R_\d+$/.test(String(x.symbol || "")) || /^1HZ\d+V$/.test(String(x.symbol || ""));

function scan() {
  return new Promise(resolve => {
    const ws = new WebSocket(WS_URL), rows = new Map(), pending = new Set();
    let opened = false, done = false, nextId = 97000, symbols = [];
    const send = (payload, key) => { const id = ++nextId; pending.add(key); ws.send(JSON.stringify({...payload, req_id:id})); requests.set(id,key); };
    const requests = new Map();
    const finish = reason => {
      if (done) return; done = true; clearTimeout(timer);
      try { ws.close(1000, "market scan complete"); } catch {}
      const markets = [...rows.values()].map(row => {
        const digits = row.digits || [], n = digits.length;
        const even = digits.filter(d => d % 2 === 0).length;
        const odd = n - even, p = n ? even / n : 0.5;
        const z = n ? Math.abs(p - 0.5) / Math.sqrt(0.25 / n) : 0;
        const strength = n ? Math.min(100, Math.round(z * 12.5)) : 0;
        const side = even === odd ? "NEUTRAL" : even > odd ? "EVEN" : "ODD";
        const q = row.quotes || {};
        const valid = Object.values(q).filter(x => x.available);
        const best = valid.sort((a,b) => b.net_return_pct - a.net_return_pct)[0] || null;
        return {...row, sample_size:n, even_count:even, odd_count:odd,
          even_pct:n ? Number((even/n*100).toFixed(2)) : null,
          odd_pct:n ? Number((odd/n*100).toFixed(2)) : null,
          deviation_z:Number(z.toFixed(2)), signal_side:side, signal_strength:strength,
          best_quote:best, digits:undefined};
      }).sort((a,b)=>b.signal_strength-a.signal_strength || a.symbol.localeCompare(b.symbol));
      resolve({ok:reason==="SCAN_COMPLETE",mode:"READ_ONLY_ALL_VOLATILITY_MARKET_SCAN",
        currency:"USD",duration:1,duration_unit:"t",reason,scanned:markets.length,
        eligible:markets.filter(x=>x.even_available||x.odd_available).length,
        markets,scanned_at:Date.now(),
        ranking_basis:"Absolute recent even/odd frequency deviation from 50/50, normalized z-score over up to 500 latest ticks.",
        warning:"This is a descriptive historical imbalance, not a proven predictive edge or profitability ranking. No trades are placed."});
    };
    const timer = setTimeout(()=>finish(opened?"SCAN_TIMEOUT":"PUBLIC_WS_HANDSHAKE_TIMEOUT"),28000);
    ws.addEventListener("open",()=>{opened=true;send({active_symbols:"brief"},"symbols");});
    ws.addEventListener("message",event=>{
      let msg; try{msg=JSON.parse(event.data)}catch{return}
      const id=Number(msg?.req_id), key=requests.get(id); if(!key)return;
      requests.delete(id); pending.delete(key);
      if(key==="symbols"){
        const active=Array.isArray(msg.active_symbols)?msg.active_symbols:[];
        symbols=active.filter(isVolatility).map(x=>({symbol:x.symbol,name:x.display_name||x.symbol}));
        if(!symbols.length)symbols=FALLBACK.map(symbol=>({symbol,name:symbol}));
        for(const s of symbols){
          rows.set(s.symbol,{...s,contracts_checked:false,even_available:false,odd_available:false,quotes:{},errors:[],digits:[]});
          send({ticks_history:s.symbol,count:500,end:"latest",style:"ticks"},"ticks:"+s.symbol);
          send({contracts_for:s.symbol},"contracts:"+s.symbol);
        }
      } else if(key.startsWith("ticks:")){
        const symbol=key.slice(6), row=rows.get(symbol);
        if(row&&!msg.error){
          const prices=msg?.history?.prices||[];
          row.digits=prices.map(v=>{const s=String(v);const clean=s.includes(".")?s.replace(".",""):s;const digit=Number(clean.slice(-1));return Number.isInteger(digit)&&digit>=0&&digit<=9?digit:null;}).filter(v=>v!==null);
        } else if(row&&msg.error) row.errors.push({stage:"ticks_history",message:msg.error.message});
      } else if(key.startsWith("contracts:")){
        const symbol=key.slice(10), row=rows.get(symbol); if(!row)return;
        row.contracts_checked=true;
        const available=msg?.contracts_for?.available||[];
        for(const type of TYPES){
          const found=available.some(x=>x.contract_type===type);
          const side=type==="DIGITEVEN"?"EVEN":"ODD";
          row[side.toLowerCase()+"_available"]=found;
          if(found)send({proposal:1,amount:1,basis:"stake",contract_type:type,currency:"USD",duration:1,duration_unit:"t",underlying_symbol:symbol},"quote:"+symbol+":"+side);
        }
        if(msg.error)row.errors.push({stage:"contracts_for",message:msg.error.message});
      } else if(key.startsWith("quote:")){
        const [,symbol,side]=key.split(":"), row=rows.get(symbol); if(!row)return;
        if(msg.error){row.quotes[side]={available:false,error:msg.error.code,message:msg.error.message};}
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
  try{const result=await scan();return res.status(result.ok?200:503).json(result);}
  catch(error){return res.status(503).json({ok:false,reason:"DIGIT_SCAN_FAILED",error:String(error?.message||"unknown")});}
}