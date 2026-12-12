/**
 * Pure helpers for the offline ROOT patch page. The bridge owns every device action;
 * this module only decides what the page may offer and how a plan is described, so the
 * answers stay testable without a WebView.
 */

export type PatchFamily = "alpha" | "lkm" | "kp";

export interface PatchSchemeOption {
  id: string;
  label: string;
  family: PatchFamily;
}

/** Scheme ids mirror `src/Patch/PatchSchemes.cs`; the bridge normalizes unknown ids to Alpha. */
export const PATCH_SCHEMES: readonly PatchSchemeOption[] = [
  { id: "Alpha", label: "Magisk Alpha", family: "alpha" },
  { id: "KernelSU LKM", label: "KernelSU（LKM）", family: "lkm" },
  { id: "SukiSU LKM", label: "SukiSU（LKM）", family: "lkm" },
  { id: "ReSukiSU LKM", label: "ReSukiSU（LKM）", family: "lkm" },
  { id: "APatch", label: "APatch（KernelPatch）", family: "kp" },
  { id: "FolkPatch", label: "FolkPatch（KernelPatch）", family: "kp" },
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
  if (!plan) return "请先选择源镜像并生成修补方案";
  if (!plan.sourceImage) return "请先选择 boot.img / init_boot.img";
  if (!plan.partition) return "方案未解析出目标分区";
  if (!isWritablePatchPartition(plan.partition))
    return `目标分区 ${plan.partition} 不可写：脱机修补只允许 boot / init_boot`;
  if (!plan.resourceOk)
    return plan.missing.length > 0 ? `缺少资源：${plan.missing.join("；")}` : "修补资源不完整";
  return null;
}

/** One-line plan summary for the status row. */
export function describePlan(plan: PatchPlanFacts | null): string {
  if (!plan) return "尚未生成方案";
  const size = plan.partition ? `目标分区 ${plan.partition}` : "分区未解析";
  return plan.resourceOk ? `方案就绪 · ${size}` : `方案不可执行 · ${size}`;
}
