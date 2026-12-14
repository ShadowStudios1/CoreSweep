import { useState } from 'react';
import { bridge } from '../lib/bridge';
import { formatBytes } from '../utils/format';

type Hit = {name:string;path:string;bytes:number;note:string};
export function CacheRules({inspect}:{inspect:(path:string)=>void}) {
  const [names,setNames] = useState<string>(localStorage.cacheNames || '');
  const [hits,setHits] = useState<Hit[]>();
  const [message,setMessage] = useState('');
  const [busy,setBusy] = useState(false);
  async function run() {
    setMessage(''); setBusy(true); setHits(undefined);
    try {
      const list = names.split('\n').map(s=>s.trim()).filter(Boolean);
      const results = await bridge.tool<Hit[]>('inspectCaches',{names:list});
      setHits(results); localStorage.cacheNames = list.join('\n');
    } catch(e) {setMessage(String(e));}
    finally {setBusy(false);}
  }
  return <details className="panel">
    <summary>Inspect more caches · Custom rules</summary>
    <p>Search the index for browser, messaging, game, build, creative, container and AI folders. Review only. Custom lists accept up to 24 exact folder names, one per line.</p>
    <textarea className="field w-full my-3 py-2" rows={2} aria-label="Extra folder names" placeholder="MyAppCache" maxLength={1560} value={names} onChange={e=>setNames(e.target.value)}/>
    <div className="actions"><button className="action" disabled={busy} onClick={run}>{busy ? 'Checking…' : 'Save and inspect'}</button>
      <button className="text-link" disabled={!names.trim()} onClick={() => navigator.clipboard.writeText(names).then(()=>setMessage('Copied folder list.')).catch(()=>setMessage('Select and copy the list manually.'))}>Copy list</button></div>
    {message && <p role="status">{message}</p>}
    {hits && <p>{hits.length} matches among the largest 100 folders over 1 MB. Results can overlap.</p>}
    {hits?.map(h=><div key={h.path} className="row my-4"><div className="min-w-0"><b className="truncate block" title={h.path}>{h.path}</b><p>{h.note}</p></div>
      <button className="text-link shrink-0" onClick={()=>inspect(h.path)}>{formatBytes(h.bytes)} · Open</button></div>)}
  </details>;
}
