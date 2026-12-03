import { test } from "node:test";
import assert from "node:assert/strict";

import {
  DoneBuffer,
  buildDoneKey,
  doneIdentitiesMatch,
  moduleDoneMatchesTag,
  DONE_BUFFER_CAPACITY,
  DONE_TIMEOUT_MS,
  OPERATION,
} from "../src/lib/awaitDone.ts";
import { LongTaskSession } from "../src/lib/longTaskSession.ts";
import { api } from "../src/lib/api.ts";

interface TestEvent {
  operation?: string;
  operationId?: number;
  epoch?: string;
  label: string;
}

function captureWarnings(): { warnings: string[]; restore: () => void } {
  const warnings: string[] = [];
  const original = console.warn;
  console.warn = (...args: unknown[]) => warnings.push(args.map(String).join(" "));
  return {
    warnings,
    restore: () => {
      console.warn = original;
    },
  };
}

test("default buffer capacity matches the shared constant", () => {
  assert.equal(DONE_BUFFER_CAPACITY, 8);
});

test("eviction warns with the evicted operationId and keeps the newest entry", () => {
  const buffer = new DoneBuffer<TestEvent>(2);
  const sink = captureWarnings();
  try {
    buffer.store({ operation: OPERATION.ouga, operationId: 1, epoch: "e1", label: "oldest" });
    buffer.store({ operation: OPERATION.ouga, operationId: 2, epoch: "e2", label: "middle" });
    buffer.store({ operation: OPERATION.ouga, operationId: 3, epoch: "e3", label: "newest" });
  } finally {
    sink.restore();
  }

  assert.equal(buffer.size, 2);
  assert.equal(sink.warnings.length >= 1, true);
  assert.match(sink.warnings[0], /operationId=1/);
  const newest = buffer.take({ operation: OPERATION.ouga, operationId: 3 });
  assert.equal(newest?.label, "newest");
  assert.equal(buffer.take({ operation: OPERATION.ouga, operationId: 1 }), undefined);
});

test("eviction does not affect a normal match within capacity", () => {
  const buffer = new DoneBuffer<TestEvent>(4);
  buffer.store({ operation: OPERATION.twrp, operationId: 11, epoch: "t1", label: "boot" });
  const hit = buffer.take({ operation: OPERATION.twrp, operationId: 11 });
  assert.equal(hit?.label, "boot");
  assert.equal(buffer.size, 0);
});

test("a payload without epoch is refused by the buffer and cannot match any waiter", () => {
  const buffer = new DoneBuffer<TestEvent>(2);
  buffer.store({ operation: OPERATION.module, operationId: 7, label: "legacy" });
  assert.equal(buffer.size, 0);
  assert.equal(buffer.take({ operation: OPERATION.module, operationId: 7 }), undefined);
  assert.equal(buildDoneKey({ operation: OPERATION.module, operationId: 7 }), "");
});

test("identities with the same operationId but different epochs do not match", () => {
  const stale = { operation: OPERATION.payload, operationId: 5, epoch: "2026-01-01T00:00:00.000Z" };
  const fresh = { operation: OPERATION.payload, operationId: 5, epoch: "2026-12-03T00:00:00.000Z" };
  assert.equal(doneIdentitiesMatch(stale, fresh), false);
  assert.equal(doneIdentitiesMatch(fresh, stale), false);
});

test("same id but different channel operation does not match", () => {
  const a = { operation: OPERATION.ouga, operationId: 9, epoch: "a" };
  const b = { operation: OPERATION.twrp, operationId: 9, epoch: "a" };
  assert.equal(doneIdentitiesMatch(a, b), false);
});

test("buildDoneKey uses the composite key and returns an empty key without epoch", () => {
  assert.equal(
    buildDoneKey({ operation: OPERATION.payload, operationId: 3, epoch: "p1" }),
    "payload:3:p1"
  );
  assert.equal(buildDoneKey({ operation: OPERATION.payload, operationId: 3 }), "");
  assert.equal(buildDoneKey({ operation: OPERATION.payload, epoch: "p1" }), "");
});

test("store skips events without a numeric operationId and never evicts for them", () => {
  const buffer = new DoneBuffer<TestEvent>(2);
  const sink = captureWarnings();
  try {
    buffer.store({ operation: OPERATION.ouga, epoch: "e1", label: "dead" });
    buffer.store({ operation: OPERATION.ouga, operationId: 2, epoch: "e2", label: "live-a" });
    buffer.store({ operation: OPERATION.ouga, operationId: 3, epoch: "e3", label: "live-b" });
  } finally {
    sink.restore();
  }

  assert.equal(buffer.size, 2);
  assert.equal(sink.warnings.length, 0);
  assert.equal(buffer.take({ operationId: 2 })?.label, "live-a");
  assert.equal(buffer.take({ operationId: 3 })?.label, "live-b");
});

test("clear at a new task acceptance drops stale entries so they cannot crowd out the current event", () => {
  const buffer = new DoneBuffer<TestEvent>(2);
  buffer.store({ operation: OPERATION.twrp, operationId: 1, epoch: "old1", label: "stale-1" });
  buffer.store({ operation: OPERATION.twrp, operationId: 2, epoch: "old2", label: "stale-2" });

  // New task accepted at the watch entry: drop leftovers from the superseded task.
  buffer.clear();
  buffer.store({ operation: OPERATION.twrp, operationId: 11, epoch: "new1", label: "current-1" });
  buffer.store({ operation: OPERATION.twrp, operationId: 12, epoch: "new2", label: "current-2" });

  assert.equal(buffer.size, 2);
  assert.equal(buffer.take({ operationId: 11 })?.label, "current-1");
  assert.equal(buffer.take({ operationId: 12 })?.label, "current-2");
  assert.equal(buffer.take({ operationId: 1 }), undefined);
});

test("a stale event with a mismatched epoch is rejected and stays buffered for its own round", () => {
  const buffer = new DoneBuffer<TestEvent>(4);
  buffer.store({ operation: OPERATION.payload, operationId: 12, epoch: "2026-01-01T00:00:00.000Z", label: "old" });

  const hit = buffer.take({ operation: OPERATION.payload, operationId: 12, epoch: "2026-12-03T00:00:00.000Z" });
  assert.equal(hit, undefined);
  assert.equal(buffer.size, 1);
});

test("late done after the previous round ended cannot match a new waiter with the same operationId", () => {
  const buffer = new DoneBuffer<TestEvent>(4);
  buffer.store({ operation: OPERATION.payload, operationId: 5, epoch: "old-epoch", label: "stale" });

  // New task accepted at the watch entry: leftovers from the superseded round
  // are dropped before the new waiter subscribes.
  buffer.clear();

  const hit = buffer.take({ operation: OPERATION.payload, operationId: 5, epoch: "new-epoch" });
  assert.equal(hit, undefined);
  assert.equal(buffer.size, 0);
});

test("matching succeeds only when the buffered event and waiter share the same epoch", () => {
  const buffer = new DoneBuffer<TestEvent>(4);
  buffer.store({ operation: OPERATION.payload, operationId: 21, epoch: "e-same", label: "live" });

  const hit = buffer.take({ operation: OPERATION.payload, operationId: 21, epoch: "e-same" });
  assert.equal(hit?.label, "live");
  assert.equal(buffer.size, 0);
});

test("session rejectCancel clears watchdog and fallback timers, then ignores progress", () => {
  let watchdogCleared = 0;
  const watchdog = { clear: () => watchdogCleared++ } as never;
  let clearedTimers = 0;
  const timers: ReturnType<typeof setTimeout>[] = [];
  const session = new LongTaskSession({
    setTimeout: ((fn: () => void, ms: number) => {
      const id = { fn, ms } as unknown as ReturnType<typeof setTimeout>;
      timers.push(id);
      return id;
    }) as typeof setTimeout,
    clearTimeout: (() => {
      clearedTimers++;
    }) as typeof clearTimeout,
  });

  session.start(5);
  session.setWatchdog(watchdog);
  session.armCancelFallback(60_000, () => undefined);
  session.rejectCancel();

  assert.equal(watchdogCleared, 1);
  assert.equal(clearedTimers >= 1, true);
  assert.equal(session.fallbackArmed, false);
  assert.equal(session.busy, false);
  assert.equal(session.activeId, null);
  assert.equal(session.acceptsProgress(), false);
});

test("released session ignores a late progress event and never re-arms the watchdog", () => {
  let watchdogCleared = 0;
  let watchdogArmed = 0;
  const watchdog = { clear: () => watchdogCleared++ } as never;
  const session = new LongTaskSession({
    setTimeout: (() => 0 as unknown as ReturnType<typeof setTimeout>) as typeof setTimeout,
    clearTimeout: (() => undefined) as typeof clearTimeout,
  });

  session.start(7);
  session.setWatchdog(watchdog);
  session.rejectCancel();

  // Simulate a late progress event after the rejected cancel released the
  // session: progress is refused, the refresh path must not arm a replacement
  // watchdog, and with no watchdog armed its timeout callback (the cancel
  // request) cannot fire, so cancel stays at zero calls.
  assert.equal(session.acceptsProgress(), false);
  session.refreshWatchdog(() => {
    watchdogArmed++;
    return { clear: () => undefined } as never;
  });

  assert.equal(watchdogCleared, 1);
  assert.equal(watchdogArmed, 0);
  assert.equal(session.busy, false);
  assert.equal(session.activeId, null);
});

test("session acceptCancel stays busy and arms the post-cancel fallback", () => {
  const session = new LongTaskSession({
    setTimeout: (() => 0 as unknown as ReturnType<typeof setTimeout>) as typeof setTimeout,
    clearTimeout: (() => undefined) as typeof clearTimeout,
  });
  session.start(9);
  session.acceptCancel();
  assert.equal(session.busy, true);
  session.armCancelFallback(60_000, () => undefined);
  assert.equal(session.fallbackArmed, true);
});

test("acceptCancel clears the original watchdog so it cannot issue a second cancel", () => {
  let watchdogCleared = 0;
  let watchdogArmed = 0;
  const watchdog = { clear: () => watchdogCleared++ } as never;
  const session = new LongTaskSession({
    setTimeout: (() => 0 as unknown as ReturnType<typeof setTimeout>) as typeof setTimeout,
    clearTimeout: (() => undefined) as typeof clearTimeout,
  });

  session.start(3);
  session.setWatchdog(watchdog);
  session.acceptCancel();

  assert.equal(session.busy, true);
  assert.equal(watchdogCleared, 1);
  // The cleared watchdog must not come back through a later progress refresh.
  session.refreshWatchdog(() => {
    watchdogArmed++;
    return { clear: () => undefined } as never;
  });
  assert.equal(watchdogArmed, 0);

  session.armCancelFallback(60_000, () => undefined);
  assert.equal(session.fallbackArmed, true);
});

test("module done event without operationId matches only the active sub-operation tag", () => {
  assert.equal(moduleDoneMatchesTag("install", "install"), true);
  assert.equal(moduleDoneMatchesTag("install", "hidden-root"), false);
  assert.equal(moduleDoneMatchesTag("install", undefined), false);
  assert.equal(moduleDoneMatchesTag(null, "install"), false);
});

test("module watchdog budget meets the 10-minute tier and stays below the 20-minute edl/ouga tier", () => {
  assert.equal(DONE_TIMEOUT_MS.module >= 10 * 60_000, true);
  assert.equal(DONE_TIMEOUT_MS.module < DONE_TIMEOUT_MS.edl, true);
  assert.equal(DONE_TIMEOUT_MS.module < DONE_TIMEOUT_MS.ouga, true);
});

test("api exposes a moduleCancel wrapper for the module.cancel channel", () => {
  assert.equal(typeof api.moduleCancel, "function");
});

test("session fallback timeout releases the tracked task", () => {
  let onFallback: (() => void) | undefined;
  const session = new LongTaskSession({
    setTimeout: ((fn: () => void) => {
      onFallback = fn;
      return 0 as unknown as ReturnType<typeof setTimeout>;
    }) as typeof setTimeout,
    clearTimeout: (() => undefined) as typeof clearTimeout,
  });
  session.start(4);
  session.armCancelFallback(60_000, () => session.release());
  onFallback?.();
  assert.equal(session.busy, false);
  assert.equal(session.activeId, null);
});

