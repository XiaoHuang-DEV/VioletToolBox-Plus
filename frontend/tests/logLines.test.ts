import { test } from "node:test";
import assert from "node:assert/strict";

import { appendLogLines, LOG_LINE_CAPACITY, type LogLine } from "../src/lib/logLines.ts";

function line(index: number): LogLine {
  return { level: "info", text: `line-${index}`, ts: index };
}

test("appendLogLines keeps existing order and appends the batch", () => {
  const existing = [line(1), line(2)];
  const result = appendLogLines(existing, [line(3), line(4)], 10);
  assert.deepEqual(result.map((l) => l.text), ["line-1", "line-2", "line-3", "line-4"]);
  assert.equal(result === existing, false);
});

test("appendLogLines returns the same reference for an empty batch", () => {
  const existing = [line(1)];
  assert.equal(appendLogLines(existing, [], 10), existing);
});

test("appendLogLines trims to the newest entries when over capacity", () => {
  const existing = [line(1), line(2), line(3)];
  const result = appendLogLines(existing, [line(4), line(5)], 3);
  assert.deepEqual(result.map((l) => l.text), ["line-3", "line-4", "line-5"]);
});

test("appendLogLines drops the whole batch when capacity is zero", () => {
  assert.deepEqual(appendLogLines([line(1)], [line(2)], 0), []);
});

test("appendLogLines keeps the last LOG_LINE_CAPACITY lines of a burst", () => {
  let logs: LogLine[] = [];
  const burst = Array.from({ length: 1200 }, (_, i) => line(i));
  logs = appendLogLines(logs, burst, LOG_LINE_CAPACITY);
  assert.equal(logs.length, LOG_LINE_CAPACITY);
  assert.equal(logs[0].text, "line-700");
  assert.equal(logs[logs.length - 1].text, "line-1199");
});