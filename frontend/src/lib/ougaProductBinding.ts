/**
 * Product-binding gate helpers for OPPO/OnePlus/Realme whole-ROM flash.
 *
 * Mirrors the backend `WebUISafety` rules: a package carrying any model-specific
 * boot-chain or system partition must declare a valid expected product before
 * flashing; pure user-data packages are waived. Keep the partition class list and
 * the product pattern in sync with the backend gate when either side changes.
 */

/** Model-specific boot-chain and system partitions, case-insensitive. */
const PRODUCT_BOUND_PARTITIONS = new Set([
  "bootloader",
  "abl",
  "xbl",
  "xbl_config",
  "aop",
  "tz",
  "hyp",
  "keymaster",
  "sbl1",
  "sbl2",
  "sbl3",
  "pmic",
  "rpm",
  "uefi",
  "cmnlib",
  "cmnlib64",
  "tzdrm",
  "storsec",
  "devcfg",
  "qupfw",
  "logfs",
  "mdtp",
  "cpu",
  "dsp",
  "lk",
  "preloader",
  "modem",
  "boot",
  "init_boot",
  "vendor_boot",
  "dtbo",
  "vbmeta",
  "vbmeta_system",
  "vbmeta_vendor",
  "recovery",
  "super",
]);

/** Allowed expected-product code: letters, digits, underscore and dash, 1-64 chars. */
const EXPECTED_PRODUCT_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;

/** Strip the trailing `_a`/`_b` slot suffix from a partition name, mirroring the backend base-name rule. */
export function ougaPartitionBaseName(partition: string): string {
  const p = (partition || "").trim();
  const slot = /_(?<slot>[ab])$/i.exec(p);
  return slot ? p.slice(0, slot.index) : p;
}

/** True when the selected package carries any boot-chain partition that requires product binding. */
export function ougaRequiresProductBinding(partitionNames: readonly string[]): boolean {
  return partitionNames.some((name) =>
    PRODUCT_BOUND_PARTITIONS.has(ougaPartitionBaseName(name).toLowerCase())
  );
}

/** True when the declared product code matches the backend expected-product pattern. */
export function isValidExpectedProduct(product: string): boolean {
  return EXPECTED_PRODUCT_PATTERN.test((product || "").trim());
}
