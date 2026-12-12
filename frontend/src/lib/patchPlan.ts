/**
 * Pure helpers for the offline ROOT patch page. The bridge owns every device action;
 * this module only decides what the page may offer and how a plan is described, so the
 * answers stay testable without a WebView.
 */

import { translate, type I18nKey } from "../i18n/translate.ts";

export type PatchFamily = "alpha" | "lkm" | "kp";

export interface PatchSchemeOption {
  id: string;
  labelKey: I18nKey;
  family: PatchFamily;
}

/** Scheme ids mirror `src/Patch/PatchSchemes.cs`; the bridge normalizes unknown ids to Alpha. */
export const PATCH_SCHEMES: readonly PatchSchemeOption[] = [
  { id: "Alpha", labelKey: "patchPlan.scheme.alpha", family: "alpha" },
  { id: "KernelSU LKM", labelKey: "patchPlan.scheme.kernelSu", family: "lkm" },
  { id: "SukiSU LKM", labelKey: "patchPlan.scheme.sukiSu", family: "lkm" },
  { id: "ReSukiSU LKM", labelKey: "patchPlan.scheme.reSukiSu", family: "lkm" },
  { id: "APatch", labelKey: "patchPlan.scheme.aPatch", family: "kp" },
  { id: "FolkPatch", labelKey: "patchPlan.scheme.folkPatch", family: "kp" },
];

export function schemeFamily(schemeId: string): PatchFamily {
  return PATCH_SCHEMES.find((s) => s.id === schemeId)?.family ?? "alpha";
}

/** LKM schemes need a KMI (e.g. android14-6.1) before the module can be picked. */
export function needsKmi(schemeId: string): boolean {
  return schemeFamily(schemeId) === "lkm";
}

/** Only boot and init_boot are writable by the patched-image entry; the backend re-checks. */
export function isWritablePatchPartition(partition: string): boolean {
  return partition === "boot" || partition === "init_boot";
}

export interface PatchPlanFacts {
  sourceImage: string;
  partition: string;
  resourceOk: boolean;
  missing: string[];
}

/**
 * Why the plan cannot run yet, or null when it can. Kept separate from the page so the
 * wording and the decision stay in one place.
 */
export function planBlockReason(plan: PatchPlanFacts | null): string | null {
  if (!plan) return translate("patchPlan.block.noPlan");
  if (!plan.sourceImage) return translate("patchPlan.block.noSource");
  if (!plan.partition) return translate("patchPlan.block.noPartition");
  if (!isWritablePatchPartition(plan.partition)) {
    return translate("patchPlan.block.notWritable", { partition: plan.partition });
  }
  if (!plan.resourceOk) {
    if (plan.missing.length === 0) return translate("patchPlan.block.incomplete");
    return translate("patchPlan.block.missing", {
      names: plan.missing.join(translate("common.stepSeparator")),
    });
  }
  return null;
}

/** One-line plan summary for the status row. */
export function describePlan(plan: PatchPlanFacts | null): string {
  if (!plan) return translate("patchPlan.summary.none");
  const size = plan.partition
    ? translate("patchPlan.summary.partition", { partition: plan.partition })
    : translate("patchPlan.summary.noPartition");
  return plan.resourceOk
    ? translate("patchPlan.summary.ready", { size })
    : translate("patchPlan.summary.blocked", { size });
}
