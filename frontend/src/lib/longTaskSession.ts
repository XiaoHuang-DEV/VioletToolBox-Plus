import type { DoneWatchdog } from "./awaitDone.ts";

/**
 * Lifecycle state for a tracked long-running bridge task owned by a page.
 *
 * The session owns the watchdog handle and the post-cancel fallback timer so a
 * rejected or stale cancellation cannot leave either timer armed. Once released,
 * late progress events are ignored, which prevents a stale progress event from
 * refreshing a watchdog and re-triggering a cancel request.
 */
export type LongTaskState = "idle" | "running" | "cancel-accepted" | "released";

export interface LongTaskSessionOptions {
  setTimeout?: typeof setTimeout;
  clearTimeout?: typeof clearTimeout;
}

export class LongTaskSession {
  state: LongTaskState = "idle";
  activeId: number | null = null;

  private watchdog: DoneWatchdog | null = null;
  private fallbackHandle: ReturnType<typeof setTimeout> | null = null;
  private readonly timer: typeof setTimeout;
  private readonly clearTimer: typeof clearTimeout;

  constructor(options: LongTaskSessionOptions = {}) {
    this.timer = options.setTimeout ?? setTimeout;
    this.clearTimer = options.clearTimeout ?? clearTimeout;
  }

  /** Whether the session still tracks an active or cancel-accepted task. */
  get busy(): boolean {
    return this.state === "running" || this.state === "cancel-accepted";
  }

  /** Whether an incoming progress event may refresh the watchdog. */
  acceptsProgress(): boolean {
    return this.busy;
  }

  /** Record the task identified by `id` as the active tracked task. */
  start(id: number): void {
    this.state = "running";
    this.activeId = id;
  }

  /** Attach the current watchdog, clearing any previously armed one. */
  setWatchdog(watchdog: DoneWatchdog | null): void {
    this.watchdog?.clear();
    this.watchdog = watchdog;
  }

  /** Arm the grace timer that releases the UI if the cancel is never confirmed. */
  armCancelFallback(ms: number, onTimeout: () => void): void {
    this.clearFallback();
    this.fallbackHandle = this.timer(() => {
      this.fallbackHandle = null;
      onTimeout();
    }, ms);
  }

  /**
   * Cancel request accepted by the host; stay busy until the done event arrives.
   * The original timeout watchdog is cleared here so it cannot issue a second
   * cancel request: the 60s fallback owns the unconfirmed-cancel release, and
   * the done event still takes over on arrival.
   */
  acceptCancel(): void {
    this.watchdog?.clear();
    this.watchdog = null;
    this.state = "cancel-accepted";
  }

  /** Cancel rejected (or the call failed): release immediately and drop timers. */
  rejectCancel(): void {
    this.release();
  }

  /** Release the UI, clear every pending timer and drop the active identity. */
  release(): void {
    this.watchdog?.clear();
    this.watchdog = null;
    this.clearFallback();
    this.state = "released";
    this.activeId = null;
  }

  /** Clear and re-arm the current watchdog; no-op when none is armed. */
  refreshWatchdog(arm: () => DoneWatchdog): void {
    if (!this.watchdog) return;
    this.watchdog.clear();
    this.watchdog = arm();
  }

  clearFallback(): void {
    if (this.fallbackHandle !== null) {
      this.clearTimer(this.fallbackHandle);
      this.fallbackHandle = null;
    }
  }

  /** Whether the post-cancel fallback timer is still armed; exposed for tests. */
  get fallbackArmed(): boolean {
    return this.fallbackHandle !== null;
  }

  /** Clear pending timers on page unmount. */
  dispose(): void {
    this.release();
  }
}
