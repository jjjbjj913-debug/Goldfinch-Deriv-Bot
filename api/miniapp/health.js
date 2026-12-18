export default async function handler(req,res){
  if(req.method!=="GET"){res.setHeader("Allow","GET");return res.status(405).json({ok:false});}
  try{
    const upstream=await fetch("https://goldfinch-engine-worker.kipkiruibrian102198.workers.dev/health",{cache:"no-store"});
    const data=await upstream.json();
    res.setHeader("Cache-Control","no-store");
    return res.status(upstream.ok?200:502).json(data);
  }catch(e){
    return res.status(503).json({ok:false,worker_seen:false,status:"NO_HEARTBEAT",running:false,mode:"DEMO_ONLY"});
  }
}