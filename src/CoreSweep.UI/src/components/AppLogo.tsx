import { useEffect, useState } from 'react';
import { bridge } from '../lib/bridge';

// Request small images only for the displayed page. Keep the logo lookup independent of list sorting.
export function useLogos(ids: string[]) {
  const keys = ids.join('|');
  const [logos,setLogos] = useState<Record<string,string>>({});
  useEffect(() => {
    let current = true;
    async function load() {
      if (!keys) return;
      const list = keys.split('|');
      const images:Record<string,string> = {};
      for (let i=0; current && i<list.length; i+=32) {
        const batch = await bridge.tool<Record<string,string>>('appLogos',{ids:list.slice(i,i+32)});
        Object.assign(images,batch);
        if (current) setLogos({...images});
      }
    }
    void load().catch(()=>{});
    return () => { current = false; };
  },[keys]);
  return logos;
}

export function AppLogo({name,src}:{name:string;src?:string}) {
  const [failed, setFailed] = useState<string>();
  return src && src !== failed ? <img className="product-logo" src={src} width="36" height="36" alt=""
    decoding="async" onError={() => setFailed(src)} /> :
    <span className="product-placeholder" aria-hidden="true" style={{'--hue': (name.charCodeAt(0)*29)%360} as React.CSSProperties}>{name[0]?.toUpperCase()}</span>;
}
