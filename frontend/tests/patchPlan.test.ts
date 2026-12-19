import { test } from "node:test";
import assert from "node:assert/strict";

import {
  PATCH_SCHEMES,
  describePlan,
  isWritablePatchPartition,
  needsKmi,
  planBlockReason,
  schemeFamily,
  type PatchPlanFacts,
} from "../src/lib/patchPlan.ts";
import { ensureLang, setLang } from "../src/i18n/translate.ts";

function plan(overrides: Partial<PatchPlanFacts> = {}): PatchPlanFacts {
  return {
    sourceImage: "/tmp/boot.img",
    partition: "init_boot",
    resourceOk: true,
    missing: [],
    ...overrides,
  };
}

test("scheme families follow the backend split", () => {
  assert.equal(schemeFamily("Alpha"), "alpha");
  assert.equal(schemeFamily("KernelSU LKM"), "lkm");
  assert.equal(schemeFamily("SukiSU LKM"), "lkm");
  assert.equal(schemeFamily("ReSukiSU LKM"), "lkm");
  assert.equal(schemeFamily("APatch"), "kp");
  assert.equal(schemeFamily("FolkPatch"), "kp");
  assert.equal(schemeFamily("unknown"), "alpha");
  assert.equal(PATCH_SCHEMES.length, 6);
});

test("only LKM schemes require a KMI", () => {
  assert.equal(needsKmi("KernelSU LKM"), true);
  assert.equal(needsKmi("SukiSU LKM"), true);
  assert.equal(needsKmi("Alpha"), false);
  assert.equal(needsKmi("APatch"), false);
});

test("patched-image writes stay inside boot and init_boot", () => {
  assert.equal(isWritablePatchPartition("boot"), true);
  assert.equal(isWritablePatchPartition("init_boot"), true);
  assert.equal(isWritablePatchPartition("recovery"), false);
  assert.equal(isWritablePatchPartition("system"), false);
});

test("planBlockReason explains each blocking state", () => {
  assert.equal(planBlockReason(null), "请先选择源镜像并生成修补方案");
  assert.match(String(planBlockReason(plan({ sourceImage: "" }))), /boot\.img/);
  assert.match(String(planBlockReason(plan({ partition: "recovery" }))), /只允许 boot \/ init_boot/);
  assert.match(
    String(planBlockReason(plan({ resourceOk: false, missing: ["kptools.exe", "akpimg"] }))),
    /kptools\.exe；akpimg/
  );
  assert.equal(planBlockReason(plan()), null);
});

test("describePlan marks readiness", () => {
  assert.equal(describePlan(null), "尚未生成方案");
  assert.match(describePlan(plan()), /方案就绪.*init_boot/);
  assert.match(describePlan(plan({ resourceOk: false })), /方案不可执行/);
});

test("plan wording follows the active language", async () => {
  await ensureLang("en");
  setLang("en");
  try {
    assert.match(String(planBlockReason(plan({ partition: "recovery" }))), /boot \/ init_boot only/);
    assert.equal(describePlan(null), "No plan generated yet");
    assert.match(describePlan(plan()), /Plan ready.*init_boot/);
  } finally {
    setLang("zh");
  }
  assert.equal(describePlan(null), "尚未生成方案");
});
