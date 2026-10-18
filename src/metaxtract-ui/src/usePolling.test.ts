import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { changedSince, createPoller } from './usePolling';

/** A promise resolved or rejected from the test. */
function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

describe('createPoller', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('drops a response that arrives after a newer one', async () => {
    const requests = [deferred<string>(), deferred<string>(), deferred<string>()];
    let n = 0;
    const onData = vi.fn();
    const poller = createPoller({ load: () => requests[n++].promise, onData, intervalMs: 1000 });
    poller.start(); // request 0
    const older = poller.refresh(); // request 1
    const newer = poller.refresh(); // request 2
    requests[2].resolve('new');
    await newer;
    requests[1].resolve('old');
    await older;
    expect(onData.mock.calls).toEqual([['new']]);
    requests[0].reject(new Error('late failure'));
    await vi.advanceTimersByTimeAsync(0);
    expect(onData).toHaveBeenCalledTimes(1);
    poller.stop();
  });

  it('skips a tick while a request is still in flight, and resolves refresh to success or failure', async () => {
    const load = vi.fn<() => Promise<number>>().mockResolvedValueOnce(1);
    const onError = vi.fn();
    const poller = createPoller({ load, onData: () => {}, onError, intervalMs: 1000 });
    poller.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(load).toHaveBeenCalledTimes(1);

    const slow = deferred<number>();
    load.mockReturnValueOnce(slow.promise);
    const manual = poller.refresh();
    expect(load).toHaveBeenCalledTimes(2);
    await vi.advanceTimersByTimeAsync(1000); // tick while the manual refresh is pending: skipped
    expect(load).toHaveBeenCalledTimes(2);
    expect(poller.refresh(false)).toBe(manual); // a non-forced refresh joins the pending request
    slow.reject(new Error('down'));
    expect(await manual).toBe(false);
    expect(onError).toHaveBeenCalledTimes(1);

    load.mockResolvedValue(3);
    await vi.advanceTimersByTimeAsync(1000);
    expect(load).toHaveBeenCalledTimes(3);
    expect(await poller.refresh()).toBe(true);
    poller.stop();
  });

  it('pauses while hidden and loads again when visible', async () => {
    let hidden = false;
    const load = vi.fn(() => Promise.resolve(0));
    const poller = createPoller({ load, onData: () => {}, intervalMs: 1000, isHidden: () => hidden });
    poller.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(load).toHaveBeenCalledTimes(1);
    hidden = true;
    poller.visibilityChanged();
    await vi.advanceTimersByTimeAsync(5000);
    expect(load).toHaveBeenCalledTimes(1);
    hidden = false;
    poller.visibilityChanged();
    await vi.advanceTimersByTimeAsync(0);
    expect(load).toHaveBeenCalledTimes(2);
    await vi.advanceTimersByTimeAsync(1000);
    expect(load).toHaveBeenCalledTimes(3);
    poller.stop();
  });

  it('switches to a new interval for the pending tick', async () => {
    const load = vi.fn(() => Promise.resolve(0));
    const poller = createPoller({ load, onData: () => {}, intervalMs: 5000 });
    poller.start();
    await vi.advanceTimersByTimeAsync(0);
    poller.setIntervalMs(1500);
    await vi.advanceTimersByTimeAsync(1500);
    expect(load).toHaveBeenCalledTimes(2);
    poller.stop();
  });
});

describe('changedSince', () => {
  it('reports only changed values', () => {
    const last = { current: '' };
    expect(changedSince(last, { a: 1 })).toBe(true);
    expect(changedSince(last, { a: 1 })).toBe(false);
    expect(changedSince(last, { a: 2 })).toBe(true);
  });
});
