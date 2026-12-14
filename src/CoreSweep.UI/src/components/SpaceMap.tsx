import { useEffect, useState } from 'react';
import { ArrowUp, ChartDonut, SquaresFour } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { DriveScanSummary, StorageNodeDto as Node } from '../types/ipc';
import { formatBytes, scanLabel } from '../utils/format';
import { palette } from './Charts';

export function Dial({ percent }: { percent: number }) {
  return <div className="dial">
    <svg viewBox="-128 -128 256 256" aria-hidden>
      <circle r={82} stroke="var(--line)" fill="none"/>
      {Array.from({length: 100}, (_,i) => <path key={i} transform={`rotate(${i*3.6})`}
        d={i % 5 === 0 ? 'M0 -90 V-118' : 'M0 -96 V-118'} strokeWidth="4" strokeLinecap="round"
        stroke={i < percent ? 'var(--mint)' : 'var(--line)'} style={{animationDelay: i*6+'ms'}} />)}
    </svg>
    <div><strong>{Math.round(percent)}<small>%</small></strong><span>Used space</span></div>
  </div>;
}

type Cell = { node: Node; index: number; kids: Node[] };
const size = (cells: Cell[]) => cells.reduce((n,c) => n+c.node.allocatedBytes,0);
function layout(cells: Cell[], x=0,y=0,w=100,h=100): (Cell & {x:number;y:number;w:number;h:number})[] {
  if (!cells.length) return [];
  if (cells.length === 1) return [{...cells[0],x,y,w,h}];
  const total = size(cells);
  let split = 1;
  while (split < cells.length-1 && size(cells.slice(0,split)) < total/2) split++;
  const a = cells.slice(0,split), b = cells.slice(split);
  const r = size(a)/total;
  return w*1.65 > h ? [...layout(a,x,y,w*r,h), ...layout(b,x+w*r,y,w*(1-r),h)] :
    [...layout(a,x,y,w,h*r), ...layout(b,x,y+h*r,w,h*(1-r))];
}
const visible = (nodes: Node[]) => nodes.filter(n => n.allocatedBytes > 0);
export function SpaceMap({scan}: {scan: DriveScanSummary}) {
  const [trail, setTrail] = useState<Node[]>([]);
  const [cells,setCells] = useState<Cell[]>([]);
  const [tree,setTree] = useState(false);
  const [hover,setHover] = useState<Node>();
  const [error,setError] = useState('');
  const current = trail.at(-1);
  const total = current?.allocatedBytes ?? scan.totalAllocatedBytes;
  useEffect(() => {
    let valid = true;
    setHover(undefined); setCells([]); setError('');
    async function read() {
      const nodes = visible(current ? await bridge.getChildren(current.nodeId,'allocated',true,0,16) : scan.topChildren.slice(0,16));
      const result = await Promise.all(nodes.map(async (node,index) => ({
        node,index,kids: index < 8 && node.isDirectory ? visible(await bridge.getChildren(node.nodeId,'allocated',true,0,12)) : []
      })));
      if (valid) setCells(result);
    }
    void read().catch(e => { if (valid) setError(String(e)); });
    return () => { valid = false; };
  }, [scan,current]);
  function pick(n: Node) {
    if (n.isDirectory && n.hasChildren) setTrail([...trail,n]);
    else { setHover(n); void bridge.executeRemediation('OpenFolder',n.fullPath).then(r => setError(r.ok ? '' : r.message)).catch(e => setError(String(e))); }
  }
  const label = (n:Node) => n.name+' · '+formatBytes(n.allocatedBytes,1);
  let angle = 0;
  return <article className="panel space-map">
    <div className="row">
      <div className="actions min-w-0">
        <button className="icon-btn" disabled={!trail.length} aria-label="Parent folder" onClick={() => setTrail(trail.slice(0,-1))}><ArrowUp/></button>
        <h2 className="truncate" title={current?.fullPath ?? scan.rootPath}>{current?.name ?? scanLabel(scan.rootPath)}</h2>
      </div>
      <div className="actions">
        <button className="action" aria-pressed={!tree} onClick={() => setTree(false)}><ChartDonut/>Sunburst</button>
        <button className="action map-toggle" aria-pressed={tree} onClick={() => setTree(true)}><SquaresFour/>Treemap</button>
      </div>
    </div>
    <div className="map-body">
      {tree ? <div className="tiles appear">{layout(cells).map(({node,index,x,y,w,h}) =>
        <button className="tile" key={node.nodeId} title={label(node)} onClick={() => pick(node)} onMouseEnter={() => setHover(node)}
          style={{left:x+'%',top:y+'%',width:w+'%',height:h+'%',background:palette[index%palette.length]}}>
          {w>15 && h>12 && <><b className="truncate block">{node.name}</b>{h>20 && formatBytes(node.allocatedBytes,1)}</>}
        </button>)}</div> :
        <div className="burst appear">
          <svg viewBox="-125 -125 250 250">
            {[79,108].map(r => <circle key={r} r={r} fill="none" stroke="var(--line)" strokeWidth={r===79?32:21}/>)}
            {cells.map(({node,index,kids}) => {
              let start = angle;
              angle += node.allocatedBytes/(total || 1);
              function arc(n:Node,r:number,offset:number,opacity:number) {
                const ratio = n.allocatedBytes/(total || 1);
                return <circle key={n.nodeId} transform="rotate(-90)" pathLength={1} r={r} stroke={palette[index%palette.length]}
                  strokeWidth={r===79?32:21} strokeDasharray={`${ratio*.994-Math.min(.002,ratio/4)} 1`} strokeDashoffset={-offset}
                  fill="none" opacity={hover?.nodeId === n.nodeId ? 1 : opacity} onMouseEnter={() => setHover(n)} onClick={() => pick(n)}>
                  <title>{label(n)}</title></circle>;
              }
              return <g key={node.nodeId}>{arc(node,79,start,.95)}
                {(kids.length ? kids : [node]).map((n,i) => {
                  const el = arc(n,108,start,i%2 ? .8 : .54);
                  start += n.allocatedBytes/(total || 1);
                  return el;
                })}</g>;
            })}
          </svg>
          <div><b>{formatBytes(hover?.allocatedBytes ?? total,1)}</b><span className="truncate">{hover?.name ?? 'On disk'}</span></div>
        </div>}
      <div className="map-key">{cells.map(({node,index}) => <button key={node.nodeId}
        onMouseEnter={() => setHover(node)} onClick={() => pick(node)} title={node.isDirectory ? 'Zoom into folder' : 'Show in Explorer'}>
        <i style={{background:palette[index%palette.length]}}/><span className="truncate">{node.name}</span>
        <b>{formatBytes(node.allocatedBytes,1)}</b></button>)}</div>
    </div>
    <p className="truncate">{error || (hover ? label(hover) : 'Select a folder to zoom in or a file to reveal it in Explorer.')} · Largest {cells.length} entries</p>
  </article>;
}
