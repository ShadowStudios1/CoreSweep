import { useEffect, useRef, useState } from 'react';
import { formatBytes, formatNumber } from '../utils/format';

function useEasedValue(target: number): number {
  const [display, setDisplay] = useState(target);
  const currentRef = useRef(target);

  useEffect(() => {
    const start = currentRef.current;
    const end = target;
    if (start === end) return;

    const prefersReduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    if (prefersReduced) {
      currentRef.current = end;
      setDisplay(end);
      return;
    }

    const duration = 360;
    const startTime = performance.now();
    let raf = 0;

    const step = (now: number) => {
      const t = Math.min(1, (now - startTime) / duration);
      // ease-out cubic
      const eased = 1 - Math.pow(1 - t, 3);
      const val = start + (end - start) * eased;
      currentRef.current = val;
      setDisplay(val);
      if (t < 1) raf = requestAnimationFrame(step);
      else currentRef.current = end;
    };

    raf = requestAnimationFrame(step);
    return () => cancelAnimationFrame(raf);
  }, [target]);

  return display;
}

export function AnimatedBytes({ bytes, className = '' }: { bytes: number; className?: string }) {
  const display = useEasedValue(bytes);
  return <span className={`font-mono-num ${className}`}>{formatBytes(display)}</span>;
}

export function AnimatedNumber({ value, className = '' }: { value: number; className?: string }) {
  const display = useEasedValue(value);
  return <span className={`font-mono-num ${className}`}>{formatNumber(Math.round(display))}</span>;
}
