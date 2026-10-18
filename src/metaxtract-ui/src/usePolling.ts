import { useCallback, useEffect, useRef } from 'react';

// Polling without overlapping requests or stale results: the next tick is scheduled only after the previous
// request settles, a tick is skipped while another request (a manual refresh) is still in flight, a response
// older than the last one applied is dropped, and nothing is fetched while the page is hidden.

export interface PollerOptions<T> {
  load: () => Promise<T>;
  onData: (data: T) => void;
  onError?: (error: unknown) => void;
  intervalMs: number;
  /** True while polling should pause (the browser tab is hidden). */
  isHidden?: () => boolean;
}

export interface Poller {
  /** Loads now, then every interval. */
  start(): void;
  /** Stops polling; responses still on their way are ignored. */
  stop(): void;
  /**
   * Loads now. Resolves to true when this request succeeded. With force = false a request already in flight
   * is reused instead of starting another one.
   */
  refresh(force?: boolean): Promise<boolean>;
  setIntervalMs(ms: number): void;
  /** Call on visibilitychange: pauses while hidden, loads straight away when visible again. */
  visibilityChanged(): void;
}

export function createPoller<T>(options: PollerOptions<T>): Poller {
  let timer: ReturnType<typeof setTimeout> | undefined;
  let stopped = true;
  let interval = options.intervalMs;
  // Request numbers: a response is applied only when it is newer than the last one applied.
  let issued = 0;
  let applied = 0;
  let inFlight: Promise<boolean> | null = null;

  const hidden = () => options.isHidden?.() ?? false;
  const clear = () => {
    if (timer !== undefined) clearTimeout(timer);
    timer = undefined;
  };
  const schedule = () => {
    clear();
    if (!stopped && !hidden()) timer = setTimeout(() => void tick(), interval);
  };

  const run = (): Promise<boolean> => {
    const id = ++issued;
    const request: Promise<boolean> = options
      .load()
      .then(
        (data) => {
          if (!stopped && id > applied) {
            applied = id;
            options.onData(data);
          }
          return true;
        },
        (error: unknown) => {
          if (!stopped && id > applied) {
            applied = id;
            options.onError?.(error);
          }
          return false;
        },
      )
      .finally(() => {
        if (inFlight === request) inFlight = null;
      });
    inFlight = request;
    return request;
  };

  const tick = async () => {
    timer = undefined;
    if (stopped || hidden()) return;
    if (!inFlight) await run();
    schedule();
  };

  return {
    start() {
      if (!stopped) return;
      stopped = false;
      void tick();
    },
    stop() {
      stopped = true;
      clear();
      applied = issued;
    },
    refresh(force = true) {
      if (stopped) return Promise.resolve(false);
      if (!force && inFlight) return inFlight;
      return run();
    },
    setIntervalMs(ms) {
      if (ms === interval) return;
      interval = ms;
      if (timer !== undefined) schedule();
    },
    visibilityChanged() {
      if (stopped) return;
      clear();
      if (!hidden()) void tick();
    },
  };
}

/** True (and remembers the value) when `value` differs from the last one seen: skips re-renders for unchanged polls. */
export function changedSince(last: { current: string }, value: unknown): boolean {
  const json = JSON.stringify(value);
  if (json === last.current) return false;
  last.current = json;
  return true;
}

/**
 * Polls `load` every `intervalMs` while `enabled` (see createPoller) and returns a stable refresh function.
 * `apply` and `onError` may change on every render; the latest ones are used.
 */
export function usePolling<T>(
  load: () => Promise<T>,
  apply: (data: T) => void,
  { intervalMs, enabled = true, onError }: { intervalMs: number; enabled?: boolean; onError?: (error: unknown) => void },
): (force?: boolean) => Promise<boolean> {
  const latest = useRef({ load, apply, onError, intervalMs });
  useEffect(() => {
    latest.current = { load, apply, onError, intervalMs };
  });
  const poller = useRef<Poller | null>(null);

  useEffect(() => {
    if (!enabled) return;
    const p = createPoller<T>({
      load: () => latest.current.load(),
      onData: (data) => latest.current.apply(data),
      onError: (error) => latest.current.onError?.(error),
      intervalMs: latest.current.intervalMs,
      isHidden: () => document.visibilityState === 'hidden',
    });
    poller.current = p;
    const onVisibility = () => p.visibilityChanged();
    document.addEventListener('visibilitychange', onVisibility);
    p.start();
    return () => {
      document.removeEventListener('visibilitychange', onVisibility);
      p.stop();
      if (poller.current === p) poller.current = null;
    };
  }, [enabled]);

  useEffect(() => {
    poller.current?.setIntervalMs(intervalMs);
  }, [intervalMs]);

  return useCallback((force?: boolean) => poller.current?.refresh(force) ?? Promise.resolve(false), []);
}
