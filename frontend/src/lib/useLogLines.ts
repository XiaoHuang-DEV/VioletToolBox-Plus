import { useCallback, useEffect, useRef, useState } from "react";
import { appendLogLines, LOG_LINE_CAPACITY, type LogLevel, type LogLine } from "./logLines.ts";

export type { LogLevel, LogLine };

// Host processes can emit dozens of log lines per second while flashing. Coalescing
// them into one state update per short window keeps the page from re-rendering the
// whole log list for every single line.
const FLUSH_INTERVAL_MS = 16;

interface LogLinesController {
  logs: LogLine[];
  pushLog: (level: LogLevel, text: string) => void;
  clearLogs: () => void;
}

export function useLogLines(capacity: number = LOG_LINE_CAPACITY): LogLinesController {
  const [logs, setLogs] = useState<LogLine[]>([]);
  const pendingRef = useRef<LogLine[]>([]);
  const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  const cancelTimer = useCallback(() => {
    if (timerRef.current !== null) {
      clearTimeout(timerRef.current);
      timerRef.current = null;
    }
  }, []);

  const flush = useCallback(() => {
    timerRef.current = null;
    const pending = pendingRef.current;
    if (pending.length === 0) return;
    pendingRef.current = [];
    setLogs((prev) => appendLogLines(prev, pending, capacity));
  }, [capacity]);

  const pushLog = useCallback(
    (level: LogLevel, text: string) => {
      pendingRef.current.push({ level, text, ts: Date.now() });
      // Keep the pending buffer bounded even when background timer throttling
      // delays the scheduled flush: a full buffer already holds everything the
      // visible list can show.
      if (pendingRef.current.length >= capacity) {
        cancelTimer();
        flush();
        return;
      }
      if (timerRef.current === null) {
        timerRef.current = setTimeout(flush, FLUSH_INTERVAL_MS);
      }
    },
    [capacity, cancelTimer, flush]
  );

  const clearLogs = useCallback(() => {
    pendingRef.current = [];
    cancelTimer();
    setLogs([]);
  }, [cancelTimer]);

  useEffect(
    () => () => {
      pendingRef.current = [];
      cancelTimer();
    },
    [cancelTimer]
  );

  return { logs, pushLog, clearLogs };
}