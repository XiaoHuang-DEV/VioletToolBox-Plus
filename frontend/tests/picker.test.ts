import { test } from "node:test";
import assert from "node:assert/strict";

import { pickOrNull } from "../src/lib/api.ts";

test("pickOrNull resolves the picked value on a successful pick", async () => {
  const picked = await pickOrNull(Promise.resolve({ path: "/tmp/image.img" }));
  assert.deepEqual(picked, { path: "/tmp/image.img" });
});

test("pickOrNull returns null when the picker is cancelled or rejected", async () => {
  const picked = await pickOrNull<{ path: string }>(Promise.reject(new Error("picker cancelled")));
  assert.equal(picked, null);
});
