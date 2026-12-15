import { useEffect, useState } from 'react';

export function useDisplaySettings() {
  const [display, setDisplay] = useState(() => ({
    theme: localStorage.theme || 'graphite',
    accent: localStorage.accent || 'lime',
    compact: localStorage.compact === 'true',
    hindi: localStorage.hindi === 'true',
    largeText: localStorage.largeText === 'true',
    reduced: localStorage.reduced === 'true',
  }));
  useEffect(() => {
    for (const [key, value] of Object.entries(display)) {
      document.documentElement.dataset[key] = String(value);
      localStorage.setItem(key, String(value));
    }
  }, [display]);
  return { display, setDisplay };
}
