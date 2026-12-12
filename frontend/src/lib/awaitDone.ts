/**
 * Watchdog for long-running host operations whose completion is reported
 * through a `*.done` bridge event. Each operation category has its own budget;
 * if the terminal event never arrives, the watchdog fires a timeout callback so
 * the page can reset its busy state and give the user a clear warning instead
 * of locking the UI indefinitely.
 */

import { translate } from "../i18n/translate.ts";

export type DoneCategory = "edl" | "ouga" | "module" | "payload" | "repair" | "vf" | "default";

export const DONE_TIMEOUT_MS: Record<DoneCategory, number> = {
  edl: 20 * 60_000,
  ouga: 20 * 60_000,
  module: 10 * 60_000,
  payload: 10 * 60_000,
  repair: 10 * 60_000,
  vf: 20 * 60_000,
  default: 5 * 60_000,
};

/** Warning for a task whose terminal event never arrived; localized on call. */
export function doneTimeoutMessage(): string {
  return translate("common.doneTimeout");
}

/**
 * Channel-level operation tags, mirrored from the backend `DoneEventContract`
 * constants. Every `*.done` payload carries one of these as its `operation`
 * field; the former sub-operation name now lives in `subOperation`.
 */
export const OPERATION = {
  twrp: "twrp",
  ouga: "ouga",
  basic: "basic",
  payload: "payload",
  module: "module",
  vf: "vf",
} as const;

/**
 * Capacity of the per-page late-event buffer. A page tracks at most one long
 * task at a time, and the WebUI shows one page at a time, so only a handful of
 * stale entries should ever queue behind out-of-order delivery. Eight entries
 * each hold a small plain object (low KB-level combined memory), which leaves
 * headroom for reordering without retaining unbounded memory when events stall.
 */
export const DONE_BUFFER_CAPACITY = 8;

/** Identity fields shared by every completion payload used for matching. */
export interface DoneIdentity {
  operation?: string;
  operationId?: number;
  epoch?: string;
}

/**
 * Composite buffer key: `${operation}:${operationId}:${epoch}`. Every backend
 * `*.done` payload is required to carry `epoch`; a payload missing it is a
 * malformed or legacy event and gets no usable key, so it cannot match any
 * waiter instead of falling back to the old id-only key.
 */
export function buildDoneKey(event: DoneIdentity): string {
  if (typeof event.operationId !== "number" || !event.epoch) return "";
  const channel = event.operation ?? "";
  return `${channel}:${event.operationId}:${event.epoch}`;
}

/**
 * Whether two completion identities refer to the same tracked task. Match on
 * channel tag + operationId; when both sides carry an `epoch`, it must match
 * exactly so a same-id event from an older epoch cannot resolve a later task.
 * The buffered event side is required to carry `epoch` (enforced in `store`);
 * the waiter identity has no epoch source because the bridge ack does not echo
 * the task epoch, so its epoch field stays optional.
 */
export function doneIdentitiesMatch(a: DoneIdentity, b: DoneIdentity): boolean {
  if (typeof a.operationId !== "number" || typeof b.operationId !== "number") return false;
  if (a.operationId !== b.operationId) return false;
  if (a.operation && b.operation && a.operation !== b.operation) return false;
  if (a.epoch && b.epoch && a.epoch !== b.epoch) return false;
  return true;
}

/**
 * Whether a `module.done` event without an operationId may reset the busy gate.
 * Without a numeric identity to compare, the event must carry the same
 * sub-operation tag as the busy operation; a missing or mismatched tag belongs
 * to another module flow and must not reset this page's state.
 */
export function moduleDoneMatchesTag(busyTag: string | null, subOperation?: string): boolean {
  return busyTag !== null && subOperation !== undefined && subOperation === busyTag;
}

/**
 * Small FIFO buffer for completion events that arrive before the matching
 * waiter subscribes. Entries beyond the capacity are evicted oldest-first;
 * each eviction logs a warn carrying the evicted operationId.
 *
 * Lifecycle choice: the watch entries clear this buffer when a new task is
 * accepted, rather than relying on eviction to drop stale entries under
 * pressure. Each page tracks a single long task, so anything left over after
 * the previous task settled can no longer match a waiter and would only occupy
 * capacity; the clear runs after the late-event `take`, so an event racing the
 * current subscription is still matched before leftovers are dropped.
 */
export class DoneBuffer<T extends DoneIdentity> {
  private readonly entries = new Map<string, T>();
  private readonly capacity: number;

  constructor(capacity: number = DONE_BUFFER_CAPACITY) {
    this.capacity = capacity;
  }

  /** Buffer a late completion event, evicting the oldest entry if full. */
  store(event: T): void {
    // An event without a numeric operationId can never satisfy
    // doneIdentitiesMatch; keep it out of the buffer so dead entries do not
    // consume capacity or evict live late events.
    if (typeof event.operationId !== "number") return;
    // A completion payload is required to carry an epoch. Drop malformed or
    // legacy events instead of matching them by id alone.
    if (!event.epoch) return;
    if (this.entries.size >= this.capacity) {
      const oldestKey = this.entries.keys().next().value;
      if (oldestKey !== undefined) {
        const evicted = this.entries.get(oldestKey);
        this.entries.delete(oldestKey);
        console.warn(
          `[done-buffer] late completion event evicted; operationId=${evicted?.operationId ?? "?"} operation=${evicted?.operation ?? "?"}`
        );
      }
    }
    this.entries.set(buildDoneKey(event), event);
  }

  /** Return the buffered event matching the identity, removing it on hit. */
  take(identity: DoneIdentity): T | undefined {
    for (const [key, event] of this.entries) {
      if (doneIdentitiesMatch(event, identity)) {
        this.entries.delete(key);
        return event;
      }
    }
    return undefined;
  }

  /** Drop the buffered entry matching the identity, if any. */
  remove(identity: DoneIdentity): boolean {
    for (const [key, event] of this.entries) {
      if (doneIdentitiesMatch(event, identity)) {
        this.entries.delete(key);
        return true;
      }
    }
    return false;
  }

  /** Number of buffered entries; exposed for tests. */
  get size(): number {
    return this.entries.size;
  }

  clear(): void {
    this.entries.clear();
  }
}

export interface DoneWatchdog {
  /** Cancel the watchdog after the operation finished normally. */
  clear: () => void;
  /** Restart the budget after observed progress, so long writes are not killed. */
  bump: () => void;
}

// Registry of watchdogs still armed. Pages clear their own watchdog when the
// terminal event arrives; the shell also clears the whole registry on route
// change so a timer cannot survive the page it belongs to.
const activeWatchdogs = new Set<DoneWatchdog>();

function armWatchdog(budgetMs: number, onTimeout: () => void): DoneWatchdog {
  let settled = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const arm = () => {
    if (settled) return;
    if (timer !== undefined) clearTimeout(timer);
    timer = setTimeout(() => {
      if (settled) return;
      settled = true;
      activeWatchdogs.delete(watchdog);
      onTimeout();
    }, budgetMs);
  };
  const watchdog: DoneWatchdog = {
    clear() {
      if (settled) return;
      settled = true;
      if (timer !== undefined) clearTimeout(timer);
      activeWatchdogs.delete(watchdog);
    },
    bump() {
      arm();
    },
  };
  activeWatchdogs.add(watchdog);
  arm();
  return watchdog;
}

/**
 * Start a watchdog for the given category. `onTimeout` runs at most once, when
 * the terminal event has not arrived before the category budget expires.
 */
export function startDoneWatchdog(
  category: DoneCategory,
  onTimeout: () => void
): DoneWatchdog {
  return armWatchdog(DONE_TIMEOUT_MS[category], onTimeout);
}

/**
 * Start a watchdog with an explicit budget in milliseconds, used by callers
 * whose timeout is tiered by operation type or partition size.
 */
export function startDoneWatchdogBudget(budgetMs: number, onTimeout: () => void): DoneWatchdog {
  return armWatchdog(budgetMs, onTimeout);
}

/** Clear every watchdog still armed; used when the shell navigates away. */
export function clearAllActiveWatchdogs(): void {
  for (const watchdog of activeWatchdogs) watchdog.clear();
  activeWatchdogs.clear();
}

/** Number of watchdogs still armed. Exposed for tests. */
export function activeWatchdogCount(): number {
  return activeWatchdogs.size;
}
