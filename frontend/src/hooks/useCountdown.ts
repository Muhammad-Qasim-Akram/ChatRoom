import { useCallback, useEffect, useRef, useState } from 'react';

export function formatWait(totalSeconds: number): string {
  const seconds = Math.max(0, Math.ceil(totalSeconds));
  if (seconds < 60) return `${seconds} second${seconds === 1 ? '' : 's'}`;
  const minutes = Math.floor(seconds / 60);
  const remainder = seconds % 60;
  if (remainder === 0) return `${minutes} minute${minutes === 1 ? '' : 's'}`;
  return `${minutes}m ${remainder}s`;
}

export function useCountdown(initialSeconds = 0) {
  const [seconds, setSeconds] = useState(() => Math.max(0, Math.ceil(initialSeconds)));
  const endsAtRef = useRef<number | null>(null);

  const clear = useCallback(() => {
    endsAtRef.current = null;
    setSeconds(0);
  }, []);

  const start = useCallback((nextSeconds: number) => {
    const safeSeconds = Math.max(0, Math.ceil(nextSeconds));
    if (safeSeconds === 0) {
      endsAtRef.current = null;
      setSeconds(0);
      return;
    }
    endsAtRef.current = Date.now() + safeSeconds * 1000;
    setSeconds(safeSeconds);
  }, []);

  useEffect(() => {
    if (seconds <= 0 && endsAtRef.current === null) return;
    const timer = window.setInterval(() => {
      if (endsAtRef.current === null) return;
      const remaining = Math.ceil((endsAtRef.current - Date.now()) / 1000);
      if (remaining <= 0) {
        endsAtRef.current = null;
        setSeconds(0);
      } else {
        setSeconds(remaining);
      }
    }, 250);
    return () => window.clearInterval(timer);
  }, [seconds]);

  return {
    seconds,
    isRunning: seconds > 0,
    start,
    clear,
    reset: clear,
    setSeconds,
  };
}
