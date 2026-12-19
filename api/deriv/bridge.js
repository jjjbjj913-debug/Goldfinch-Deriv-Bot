import { createHmac, timingSafeEqual } from "node:crypto";

const json = (res, status, body) => res.status(status).setHeader("Cache-Control", "no-store").json(body);

function authorized(req, raw) {
  const secret = process.env.GOLDFINCH_CONTROL_KEY;
  const stamp = req.headers["x-goldfinch-timestamp"];
  const supplied = req.headers["x-goldfinch-signature"];
  if (!secret || typeof stamp !== "string" || typeof supplied !== "string") return false;
  const ts = Number(stamp);
  if (!Number.isSafeInteger(ts) || Math.abs(Date.now() - ts) > 60_000) return false;
  const expected = createHmac("sha256", secret).update(stamp + "." + raw).digest("hex");
  const a = Buffer.from(expected, "hex");
  const b = Buffer.from(supplied, "hex");
  return a.length === b.length && timingSafeEqual(a, b);
}

function readBalance(url) {
  return new Promise((resolve) => {
    let settled = false;
    let opened = false;
    let ws;
    const finish = (result) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      try { ws?.close(1000, "diagnostic complete"); } catch {}
      resolve(result);
    };
    const timer = setTimeout(() => finish({
      ok: false, connected: opened, reason: opened ? "WS_BALANCE_TIMEOUT" : "WS_HANDSHAKE_TIMEOUT"
    }), 12000);
    try {
      ws = new WebSocket(url);
      ws.addEventListener("open", () => {
        opened = true;
        ws.send(JSON.stringify({ balance: 1, req_id: 74101 }));
      });
      ws.addEventListener("message", (event) => {
        let msg;
        try { msg = JSON.parse(event.data); } catch { return; }
        if (msg?.error) return finish({
          ok: false, connected: true, reason: "DERIV_" + String(msg.error.code || "API_ERROR")
        });
        if (msg?.msg_type === "balance" || msg?.balance) {
          const data = msg.balance || msg;
          const balance = Number(data.balance);
          if (Number.isFinite(balance)) finish({
            ok: true, connected: true, balance, currency: data.currency || null,
            loginid: data.loginid || null, reason: "AUTHENTICATED_BALANCE_RECEIVED"
          });
        }
      });
      ws.addEventListener("error", () => finish({
        ok: false, connected: opened, reason: opened ? "WS_ERROR_AFTER_OPEN" : "WS_HANDSHAKE_ERROR"
      }));
      ws.addEventListener("close", (event) => {
        if (!settled) finish({
          ok: false, connected: opened, reason: "WS_CLOSED_" + String(event.code || "UNKNOWN")
        });
      });
    } catch {
      finish({ ok: false, connected: false, reason: "WS_RUNTIME_ERROR" });
    }
  });
}


function runContract(url, market, stake, contractType, barrier, duration = 1, durationUnit = "t") {
  return new Promise((resolve) => {
    let ws, opened=false, bought=false, done=false, contractId=null;
    const finish=(result)=>{if(done)return;done=true;clearTimeout(timer);try{ws?.close(1000,"digit demo cycle complete");}catch{}resolve(result);};
    const timer=setTimeout(()=>finish({ok:false,connected:opened,reason:bought?"BUY_RESULT_UNCERTAIN":"DIGIT_WS_TIMEOUT"}),40000);
    try {
      ws=new WebSocket(url);
      ws.addEventListener("open",()=>{
        opened=true;
        ws.send(JSON.stringify({proposal:1,amount:stake,basis:"stake",contract_type:contractType,...(barrier===null?{}:{barrier:String(barrier)}),currency:"USD",duration,duration_unit:durationUnit,underlying_symbol:market,req_id:74111}));
      });
      ws.addEventListener("message",event=>{
        let msg;try{msg=JSON.parse(event.data);}catch{return;}
        if(Number(msg.req_id)===74111){
          if(msg.error)return finish({ok:false,connected:true,reason:"DERIV_"+String(msg.error.code||"PROPOSAL_REJECTED"),detail:String(msg.error.message||"")});
          const p=msg.proposal;
          if(!p?.id||!(Number(p.ask_price)>0))return finish({ok:false,connected:true,reason:"INVALID_DIGIT_PROPOSAL"});
          ws.send(JSON.stringify({buy:p.id,price:Number(p.ask_price),req_id:74112}));
        } else if(Number(msg.req_id)===74112){
          if(msg.error)return finish({ok:false,connected:true,reason:"DERIV_"+String(msg.error.code||"BUY_REJECTED"),detail:String(msg.error.message||"")});
          contractId=msg.buy?.contract_id;
          if(!contractId)return finish({ok:false,connected:true,reason:"BUY_RESULT_UNCERTAIN"});
          bought=true;
          ws.send(JSON.stringify({proposal_open_contract:1,contract_id:contractId,subscribe:1,req_id:74113}));
        } else if(Number(msg.req_id)===74113 || (contractId && msg.proposal_open_contract && String(msg.proposal_open_contract.contract_id)===String(contractId))){
          if(msg.error)return finish({ok:false,connected:true,reason:"SETTLEMENT_STREAM_ERROR",contract_id:contractId});
          const p=msg.proposal_open_contract;
          if(!p||String(p.contract_id)!==String(contractId)||!(p.is_sold||p.is_expired))return;
          const profit=Number(p.profit);
          if(!Number.isFinite(profit))return finish({ok:false,connected:true,reason:"SETTLEMENT_PROFIT_MISSING",contract_id:contractId});
          finish({ok:true,connected:true,contract_id:contractId,proposal_id:null,contract_type:contractType,barrier,duration,duration_unit:durationUnit,stake,profit,status:p.status||(profit>=0?"won":"lost"),entry_spot:p.entry_tick??null,exit_spot:p.exit_tick??null,settled_at:Date.now()});
        }
      });
      ws.addEventListener("error",()=>finish({ok:false,connected:opened,reason:bought?"BUY_RESULT_UNCERTAIN":opened?"WS_ERROR_AFTER_OPEN":"WS_HANDSHAKE_ERROR",contract_id:contractId}));
      ws.addEventListener("close",e=>{if(!done)finish({ok:false,connected:opened,reason:bought?"BUY_RESULT_UNCERTAIN":"WS_CLOSED_"+String(e.code||"UNKNOWN"),contract_id:contractId});});
    } catch { finish({ok:false,connected:false,reason:"WS_RUNTIME_ERROR"}); }
  });
}

export default async function handler(req, res) {
  if (req.method !== "POST") {
    res.setHeader("Allow", "POST");
    return json(res, 405, { ok: false, reason: "METHOD_NOT_ALLOWED" });
  }
  const body = req.body && typeof req.body === "object" ? req.body : null;
  if (!body || !["balance","digit","contract"].includes(body.action) || typeof body.otp_url !== "string") {
    return json(res, 400, { ok: false, reason: "INVALID_REQUEST" });
  }
  const raw = JSON.stringify(body);
  if (!authorized(req, raw)) return json(res, 401, { ok: false, reason: "SIGNATURE_REJECTED" });
  let parsed;
  try { parsed = new URL(body.otp_url); } catch {
    return json(res, 400, { ok: false, reason: "OTP_URL_INVALID" });
  }
  if (parsed.protocol !== "wss:" || parsed.hostname !== "api.derivws.com" ||
      parsed.pathname !== "/trading/v1/options/ws/demo" || !parsed.search) {
    return json(res, 400, { ok: false, reason: "OTP_URL_REJECTED" });
  }
  if (body.action === "digit" || body.action === "contract") {
    const isDigit = body.action === "digit";
    const allowed = isDigit ? ["DIGITEVEN","DIGITODD"] : ["CALL","PUT","DIGITOVER","DIGITUNDER","DIGITDIFF"];
    const type = isDigit ? (body.side === "EVEN" ? "DIGITEVEN" : body.side === "ODD" ? "DIGITODD" : "") : body.contract_type;
    const digitType = ["DIGITOVER","DIGITUNDER","DIGITDIFF"].includes(type);
    const barrier = digitType ? Number(body.barrier) : null;
    const duration = Number(body.duration ?? 1);
    const durationUnit = body.duration_unit ?? "t";
    if (typeof body.market !== "string" || !/^(R_(10|25|50|75|100)|1HZ(10|25|50|75|100)V|frxXAUUSD)$/.test(body.market) ||
        !Number.isFinite(body.stake) || body.stake < 0.35 || body.stake > 5 || !allowed.includes(type) ||
        (digitType && (!Number.isInteger(barrier) || barrier < 0 || barrier > 9)) ||
        !Number.isInteger(duration) || duration < 1 || duration > 10 || !["t","m"].includes(durationUnit) ||
        (body.market === "frxXAUUSD" && digitType) || (body.market !== "frxXAUUSD" && !isDigit && !digitType && durationUnit !== "t")) {
      return json(res,400,{ok:false,reason:"INVALID_CONTRACT_CONFIG"});
    }
    const result = await runContract(parsed.toString(),body.market,body.stake,type,barrier,duration,durationUnit);
    return json(res,result.ok?200:503,result);
  }
  const result = await readBalance(parsed.toString());
  return json(res, result.ok ? 200 : 503, result);
}
