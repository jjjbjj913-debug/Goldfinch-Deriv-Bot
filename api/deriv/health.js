export default async function handler(req,res){
 if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false,reason:"METHOD_NOT_ALLOWED"});}
 try{
  const upstream=await fetch("https://goldfinch-engine-worker.kipkiruibrian102198.workers.dev/health",{cache:"no-store",signal:AbortSignal.timeout(10000)});
  const data=await upstream.json();
  res.setHeader("Cache-Control","no-store, max-age=0");
  return res.status(upstream.ok?200:502).json(data);
 }catch{
  res.setHeader("Cache-Control","no-store, max-age=0");
  return res.status(503).json({ok:false,worker_seen:false,status:"NO_HEARTBEAT",running:false,mode:"DEMO_ONLY",error:"worker_unreachable"});
 }
}