import { useState } from 'react';
import { motion } from 'motion/react';
import { formatBytes, formatNumber } from '../utils/format';
import type { SpaceBucket } from '../types/ipc';

export const palette = ['var(--mint)', '#a392ff', '#66c5ff', '#ff9b72', '#ff86bc', '#58decb', '#9ba6ba'];

export function Ring({ groups, label, value, onPick, colors = palette }: {
  groups: SpaceBucket[]; label: string; value: string; onPick?: (type: string) => void; colors?: string[];
}) {
  const [hover, setHover] = useState(-1);
  const total = groups.reduce((sum, g) => sum + g.bytes, 0) || 1;
  let offset = 0;
  return <div className="ring-layout">
    <div className="space-ring">
      <svg viewBox="0 0 200 200" aria-hidden="true">
        <circle cx="100" cy="100" r="83" fill="none" stroke="#243144" strokeWidth="17" />
        {groups.map((g, i) => {
          const share = g.bytes / total;
          const start = offset;
          offset += share;
          const arc = Math.max(0, share - (share < 1 ? Math.min(share / 3, 0.006) : 0));
          return <motion.circle key={g.label} cx="100" cy="100" r="83" pathLength={1} fill="none"
            transform="rotate(-90 100 100)" stroke={colors[i]} strokeWidth={hover === i ? 22 : 17}
            initial={{ strokeDasharray: '0 1' }} animate={{ strokeDasharray: `${arc} 1`, opacity: hover < 0 || hover === i ? 1 : 0.4 }}
            strokeDashoffset={-start} transition={{ duration: 0.48, delay: i * 0.035 }}
            onMouseEnter={() => setHover(i)} onMouseLeave={() => setHover(-1)}
            onClick={() => onPick?.(g.label)} style={{ cursor: onPick ? 'pointer' : 'default' }} />;
        })}
      </svg>
      <div><strong>{groups[hover] ? formatBytes(groups[hover].bytes, 1) : value}</strong>
        <span>{groups[hover]?.label ?? label}</span></div>
    </div>
    <div className="legend">{groups.map((g, i) =>
      <button key={g.label} onMouseEnter={() => setHover(i)} onMouseLeave={() => setHover(-1)}
        onFocus={() => setHover(i)} onBlur={() => setHover(-1)} onClick={() => onPick?.(g.label)}
        disabled={!onPick} title={onPick ? `Explore ${formatNumber(g.files)} files` : undefined}>
        <i style={{ background: colors[i] }} />{g.label}<b>{formatBytes(g.bytes, 1)}</b>
      </button>)}</div>
  </div>;
}

export function AgeChart({ groups }: { groups: SpaceBucket[] }) {
  const peak = Math.max(1, ...groups.map(g => g.bytes));
  return <div className="histogram">
    {groups.filter(g => g.label !== 'Unknown' || g.files).map((g, i) =>
      <div key={g.label} title={`${formatNumber(g.files)} files · ${formatBytes(g.bytes)}`}>
        <div className="column">
          <b style={{ bottom: `${100 * g.bytes / peak}%` }}>{formatBytes(g.bytes, 1)}</b>
          <motion.i initial={{ scaleY: 0 }} animate={{ scaleY: g.bytes / peak }}
            transition={{ duration: .48, delay: i * .055, ease: 'easeOut' }} />
        </div>
        <span>{g.label.replace(' days', 'd').replace('Under ', '< ').replace('Over a year', '1y +')}</span>
      </div>)}
  </div>;
}

export function Meter({ ratio, color }: { ratio: number; color?: string }) {
  return <div className="meter"><motion.i initial={{ scaleX: 0 }} style={{ backgroundColor: color }}
    animate={{ scaleX: Math.min(1, Math.max(0, ratio)) }} transition={{ duration: .4, ease: 'easeOut' }} /></div>;
}
