import { invoke } from "./bridge.ts";

export { onHostEvent, isBridgeAvailable } from "./bridge.ts";

export interface DeviceInfo {
  connected: boolean;
  connectionType: string; // OS (fastboot) / ADB / EDL / not connected
  serial: string;
  deviceName: string;
  deviceCode: string;
  androidVersion: string;
  unlockStatus: string;
  versionInfo: string;
  kernelVersion: string;
  buildDate: string;
  abPartition: string;
  cpuVendor: string;
  cpuCode: string;
  cpuName: string;
  os: string;
  selinux: string;
  batteryTemp: number;
  storageUsedPercent: number;
  storageUsed: string;
  storageTotal: string;
  memoryUsedPercent: number;
  memoryUsed: string;
  memoryTotal: string;
}

export const EMPTY_DEVICE: DeviceInfo = {
  connected: false,
  connectionType: "未连接",
  serial: "",
  deviceName: "",
  deviceCode: "",
  androidVersion: "",
  unlockStatus: "",
  versionInfo: "",
  kernelVersion: "",
  buildDate: "",
  abPartition: "-",
  cpuVendor: "",
  cpuCode: "",
  cpuName: "",
  os: "",
  selinux: "",
  batteryTemp: 0,
  storageUsedPercent: 0,
  storageUsed: "0.00GB",
  storageTotal: "0GB",
  memoryUsedPercent: 0,
  memoryUsed: "0.00GB",
  memoryTotal: "0GB",
};

export interface McpToolInfo {
  name: string;
  destructive: boolean;
  confirm: string | null;
}

export interface McpToolsResult {
  tools: McpToolInfo[];
  count: number;
  destructiveCount: number;
}

/**
 * Acceptance result for a TWRP long-running operation. The host responds as soon
 * as the task is queued; completion is reported later through the `twrp.done`
 * event matched by `operationId`.
 */

export type VfMode = "adb" | "fastboot" | "none";

export interface VfDevice {
  ok: boolean;
  mode: VfMode;
  serial: string;
  product: string;
  model?: string;
  slot?: string;
  unlocked?: string;
  message?: string;
}

export interface VfPartition {
  name: string;
  lun: number;
  firstLba: number;
  lastLba: number;
  sizeBytes: number;
  sectorSize: number;
  size: string;
  start: string;
  end: string;
  writable: boolean;
  erasable: boolean;
  blockName: string;
  file: string;
}

export interface VfTableResult {
  ok: boolean;
  mode: "adb" | "fastboot";
  serial: string;
  product: string;
  partitions: VfPartition[];
}

export interface VfStartResult {
  ok: boolean;
  operationId?: number;
}

export interface VfDoneEvent {
  ok: boolean;
  operation?: string;
  subOperation?: string;
  operationId?: number;
  epoch?: string;
  error?: string;
  outputDir?: string;
  files?: string[];
  xmlFiles?: string[];
}

export interface TwrpStartResult {
  ok: boolean;
  operationId?: number;
}

/**
 * File/folder pickers are auxiliary UI actions. A rejected invoke (host
 * unavailable or timeout) must not leak as an unhandled promise rejection, so
 * the pending result is swallowed and resolved to null; callers already guard
 * the optional result with `r?.path` / `r?.paths`.
 */
export async function pickOrNull<T>(pending: Promise<T>): Promise<T | null> {
  try {
    return await pending;
  } catch {
    return null;
  }
}

export const api = {
  invoke: invoke as <T>(method: string, args?: unknown) => Promise<T>,
  deviceRefresh: () => invoke<DeviceInfo>("device.refresh"),
  deviceReboot: (mode: string) => invoke<void>("device.reboot", { mode }),
  filePick: (title: string, filter: string) =>
    pickOrNull(invoke<{ path: string } | null>("file.pick", { title, filter })),
  filePickMany: (title: string, filter: string) =>
    pickOrNull(invoke<{ paths: string[] } | null>("file.pickMany", { title, filter })),
  folderPick: (title: string) =>
    pickOrNull(invoke<{ path: string } | null>("folder.pick", { title })),
  exec: (cmd: string, args: string[], confirm?: string) =>
    invoke<{ code: number; out: string; err: string }>("cmd.exec", { cmd, args, confirm }),
  shellWindow: {
    minimize: () => invoke<void>("shell.minimize"),
    maximize: () => invoke<void>("shell.maximize"),
    close: () => invoke<void>("shell.close"),
  },

  // ── General ──
  toolPaths: () =>
    invoke<{ adb: string; fastboot: string; toolsDir: string | null }>("tool.paths"),
  shellOpenExternal: (url: string) =>
    invoke<{ ok: boolean }>("shell.openExternal", { url }),

  // ── ROM catalog ──
  romSeries: (packageType: string, brand: string) =>
    invoke<string[]>("rom.series", { packageType, brand }),
  romDevices: (packageType: string, brand: string, series: string) =>
    invoke<string[]>("rom.devices", { packageType, brand, series }),
  romVersions: (packageType: string, brand: string, series: string, device: string) =>
    invoke<string[]>("rom.versions", { packageType, brand, series, device }),
  romDownloadLink: (args: {
    packageType: string;
    brand: string;
    series: string;
    device: string;
    version: string;
  }) =>
    invoke<{ links: string[]; requestHeaders: Record<string, string>; resolveRoute: string }>(
      "rom.downloadLink",
      args
    ),

  // ── Resumable download ──
  downloadEngineStatus: () =>
    invoke<{ found: boolean; path: string | null }>("download.engineStatus"),
  downloadStart: (args: {
    url: string;
    outputDir: string;
    split: number;
    headers: string[];
    sha256?: string;
    maxBytes?: number;
  }) => invoke<{ ok: boolean; error?: string }>("download.start", args),
  downloadPause: () => invoke<{ ok: boolean; error?: string }>("download.pause"),

  // ── Download zone ──
  downloadZoneFetchList: (category: string) =>
    invoke<{ ok: boolean; items?: { name: string; url: string }[]; error?: string }>(
      "downloadZone.fetchList",
      { category }
    ),
  downloadZoneLaunchExe: (name: "neko" | "ndm") =>
    invoke<{ ok: boolean; error?: string }>("downloadZone.launchExe", { name }),

  // ── Screen mirroring ──
  mirrorStart: (args: {
    serial: string;
    bitrateMbps: number;
    maxFps: number;
    maxSize: number;
    windowWidth?: number | null;
    windowHeight?: number | null;
    clipboardSync: boolean;
    stayAwake: boolean;
    fullscreen: boolean;
    topmost: boolean;
    captureOrientation: number;
  }) => invoke<{ ok: boolean; error?: string }>("mirror.start", args),

  // ── OPPO/OnePlus/Realme flash ──
  ougaDetect: () => invoke<{ serials: string[] }>("ouga.detect"),
  ougaLoadImageFolder: (dir: string) =>
    invoke<{ partitions: { name: string; file: string; size: number; selected: boolean }[] }>(
      "ouga.loadImageFolder",
      { dir }
    ),
  ougaLoadAfterSalesFolder: (dir: string) =>
    invoke<{ partitions: { name: string; file: string; size: number; selected: boolean }[] }>(
      "ouga.loadAfterSalesFolder",
      { dir }
    ),

  // ── Visual flash / EDL ──
  vfDetect: () => invoke<VfDevice>("vf.detect"),
  vfReadTable: (mode: VfMode) => invoke<VfTableResult>("vf.readTable", { mode }),
  vfReadPartitions: (args: {
    destDir: string;
    extension: "img" | "bin";
    exportXml: boolean;
    serial?: string;
    partitions: VfPartition[];
  }) => invoke<VfStartResult>("vf.readPartitions", args),
  vfBackupGpt: (args: { destDir: string; exportXml: boolean; serial?: string }) =>
    invoke<VfStartResult>("vf.backupGpt", args),
  vfWriteSelected: (args: {
    mode: "adb" | "fastboot";
    partitions: VfPartition[];
    reboot: boolean;
    confirm: string;
    serial?: string;
  }) => invoke<VfStartResult>("vf.writeSelected", args),
  vfEraseSelected: (args: {
    mode: "adb" | "fastboot";
    partitions: VfPartition[];
    confirm: string;
    serial?: string;
  }) => invoke<VfStartResult>("vf.eraseSelected", args),
  vfStop: () => invoke<{ ok: boolean; cancelled: boolean }>("vf.stop"),
  vfLoadRomFolder: (dir: string) =>
    invoke<{
      romPath: string;
      imagesPath: string;
      isThirdParty: boolean;
      xmlFiles: { name: string; path: string }[];
    }>("vf.loadRomFolder", { dir }),
  vfLoadRomFile: (file: string) =>
    invoke<{
      romPath: string;
      imagesPath: string;
      isThirdParty: boolean;
      xmlFiles: { name: string; path: string }[];
    }>("vf.loadRomFile", { file }),
  edlReadTable: (port: string, storage?: "ufs" | "emmc") =>
    invoke<{ name: string; lun: string; start: string; end: string; size: string; file: string }[]>(
      "edl.readTable",
      { port, storage }
    ),
  edlBackupPartitions: (args: {
    port: string;
    partitions: unknown[];
    destDir: string;
    exportXml: boolean;
    storage?: "ufs" | "emmc";
  }) => invoke("edl.backupPartitions", args),
  edlFlashSelected: (args: {
    port: string;
    partitions: unknown[];
    imagesPath?: string;
    xmls?: { name: string; path: string }[];
    options: { protectLun5: boolean; skipPatch?: boolean; autoReboot: boolean };
    expectedProduct?: string;
    storage?: "ufs" | "emmc";
    confirm: string;
  }) => invoke("edl.flashSelected", args),
  edlErasePartitions: (args: {
    port: string;
    partitions: unknown[];
    confirm: string;
    storage?: "ufs" | "emmc";
  }) => invoke("edl.erasePartitions", args),
  edlFlashRom: (args: {
    port?: string;
    devprg: string;
    digest: string;
    sig?: string;
    requireDigest?: boolean;
    verify?: boolean;
    storage?: string;
    partitions: unknown[];
    options: { protectLun5: boolean; skipPatch: boolean; autoReboot: boolean };
    xmls?: { name: string; path: string }[];
    imagesPath?: string;
    expectedProduct?: string;
    confirm: string;
  }) => invoke("edl.flashRom", args),
  edlStop: () => invoke("edl.stop"),
  edlFactoryReset: (port: string, confirm: string, storage?: "ufs" | "emmc") =>
    invoke("edl.factoryReset", { port, confirm, storage }),
  edlBackupGpt: (args: { port: string; destDir: string; storage?: "ufs" | "emmc" }) =>
    invoke("edl.backupGpt", args),
  edlBackupModemFingerprint: (args: {
    port: string;
    destDir: string;
    storage?: "ufs" | "emmc";
  }) => invoke("edl.backupModemFingerprint", args),
  edlForceOem: (port: string, confirm: string, storage?: "ufs" | "emmc") =>
    invoke("edl.forceOem", { port, confirm, storage }),
  edlFormatLun: (args: {
    port: string;
    lun: string;
    confirm: string;
    storage?: "ufs" | "emmc";
  }) => invoke("edl.formatLun", args),
  edlWriteGpt: (args: {
    port: string;
    xmls: { name: string; path: string }[];
    imagesPath: string;
    confirm: string;
    storage?: "ufs" | "emmc";
  }) => invoke("edl.writeGpt", args),
  edlSlotRead: (args: { port: string; storage?: string }) => invoke("edl.slotRead", args),
  edlSlotSwitch: (args: {
    port: string;
    target: "a" | "b";
    confirm: string;
    storage?: string;
  }) => invoke("edl.slotSwitch", args),
  edlReadVersionInfo: (args: { port: string; storage?: string }) =>
    invoke("edl.readVersionInfo", args),
  twrpReadTable: () =>
    invoke<{ ok: boolean; partitions?: { name: string }[] } | null>("twrp.readTable"),
  twrpBackupPartition: (args: { partition: string; destDir: string }) =>
    invoke<TwrpStartResult | null>("twrp.backupPartition", args),
  twrpWritePartition: (args: { partition: string; file: string; confirm: string }) =>
    invoke<TwrpStartResult | null>("twrp.writePartition", args),
  twrpErasePartition: (partition: string, confirm: string) =>
    invoke<TwrpStartResult | null>("twrp.erasePartition", { partition, confirm }),

  // ── Downgrade assistant ──
  downgradeRun: (args: {
    port: number;
    pkgIndex: number;
    downloadDir: string;
    queryOnly: boolean;
    pushOnlyFile: string;
    apkPath?: string;
    installApkBeforeQuery: boolean;
    confirm: string;
  }) => invoke("downgrade.run", args),
  downgradeCancel: () => invoke("downgrade.cancel"),

  // ── Offline repair catalog ──
  repairCatalogSeries: (brand: string) =>
    invoke<string[]>("repair.catalog.series", { brand }),
  repairCatalogDevices: (brand: string, series: string) =>
    invoke<string[]>("repair.catalog.devices", { brand, series }),

  // ══ Extended endpoints ══

  // ── Offline repair (cloud after-sales package -> empty super -> fastboot flash) ──
  repairRun: (args: { brand: string; series: string; device: string }) =>
    invoke<{ ok: boolean; error?: string }>("repair.run", args),
  repairConfirmResolve: (requestId: number, allow: boolean) =>
    invoke("repair.confirm.resolve", { requestId, allow }),
  repairStop: () => invoke("repair.stop"),

  // ── Payload offline repair ──
  payloadParse: (input: string) =>
    invoke<{
      ok: boolean;
      isGenericZip?: boolean;
      partitions: { name: string; sizeReadable: string }[];
      metadata?: {
        model?: string;
        productName?: string;
        androidVersion?: string;
        versionName?: string;
        securityPatch?: string;
      } | null;
      error?: string;
    }>("payload.parse", { input }),
  payloadExtract: (args: { input: string; outDir?: string; names: string[] }) =>
    invoke<{ ok: boolean; error?: string; operationId?: number }>("payload.extract", args),
  payloadCancel: () => invoke("payload.cancel"),

  // ── OPPO/OnePlus/Realme flash ──
  ougaUnpackPayload: (args: { payload: string; scheme?: string }) =>
    invoke<{ ok: boolean; error?: string; operationId?: number }>("ouga.unpackPayload", args),
  ougaFlashStart: (args: {
    mode: string;
    dir?: string;
    clearData: boolean;
    autoReboot: boolean;
    partitionTableValidation?: boolean;
    fbdMode: boolean;
    autoBrickRecovery?: boolean;
    expectedProduct?: string;
    partitions: { name: string; file: string; size?: number }[];
    confirm: string;
  }) => invoke<{ ok: boolean; error?: string; operationId?: number }>("ouga.flashStart", args),
  ougaCancel: () =>
    invoke<{ ok: boolean; cancelled: boolean; message?: string }>("ouga.cancel"),

  // ── Module zone ──
  moduleInstall: (files: string[], confirm: string) =>
    invoke<{ ok: boolean; error?: string; operationId?: number }>("module.install", { files, confirm }),
  moduleHiddenRoot: (args: {
    zipPath: string;
    schemes: string[];
    extraLsp?: boolean;
    rescueModule?: boolean;
    confirm: string;
  }) => invoke<{ ok: boolean; error?: string; operationId?: number }>("module.hiddenRoot", args),
  moduleDownloadPackage: () =>
    invoke<{ ok: boolean; url?: string; note?: string; error?: string }>(
      "module.downloadPackage"
    ),
  moduleInstallDetectApps: (apps: string[]) =>
    invoke<{ ok: boolean; error?: string; operationId?: number }>("module.installDetectApps", { apps, confirm: "INSTALL-DETECT" }),
  moduleCancel: () =>
    invoke<{ ok: boolean; cancelled: boolean; message?: string }>("module.cancel"),

  // ── About ──
  upgradeCheck: () =>
    invoke<{ hasUpdate: boolean; version: string; error?: string }>("upgrade.check"),

  // ── Backup assistant ──
  contactsExportVcf: (savePath: string) =>
    invoke<{ ok: boolean; count: number; error?: string }>("contacts.exportVcf", { savePath, confirm: "CONTACTS-EXPORT" }),

  // ── File transfer ──
  transferPush: (local: string, remote: string) =>
    invoke<{ ok: boolean; error?: string }>("transfer.push", { local, remote, confirm: "ADB-TRANSFER" }),
  transferPull: (remote: string, destDir: string) =>
    invoke<{ ok: boolean; error?: string }>("transfer.pull", { remote, destDir }),

  // ── App management ──
  appResolveNames: (packages: string[]) =>
    invoke<{ pkg: string; appName: string; version: string }[]>("app.resolveNames", { packages }),
  appRootInstall: (apk: string) =>
    invoke<{ ok: boolean; error?: string }>("app.rootInstall", { apk, confirm: "INSTALL-ROOT" }),

  // ── ROM catalog extras ──
  romLenovoQuery: (args: { sn?: string; mtm?: string }) =>
    invoke<{
      ok: boolean;
      items?: { name: string; url: string; note: string }[];
      machine?: string;
      error?: string;
    } | null>("rom.lenovoQuery", args),
  romLaunchDownloader: (name: "neko" | "ndm") =>
    invoke<{ ok: boolean; error?: string } | null>("rom.launchDownloader", { name }),

  // ══ Basic flash extras: ADB maintenance / read-back / GPT backup / Xiaomi flash / OPPO cloud unpack ══
  basicAdbExec: (command: string, opts?: { root?: boolean; confirm?: string }) =>
    invoke<{ ok: boolean; out: string }>("basic.adbExec", {
      command,
      root: opts?.root ?? false,
      // Destructive shell verbs (pm uninstall) are gated by the bridge guard and
      // require the same confirmation phrase the MCP schema declares.
      ...(opts?.confirm ? { confirm: opts.confirm } : {}),
    }),
  basicFixAdb: () => invoke<{ ok: boolean; out: string }>("basic.fixAdb"),
  basicSwitchMtp: (confirm: string) =>
    invoke<{ ok: boolean; out: string }>("basic.switchMtp", { confirm }),
  basicForceUsbSettings: (confirm: string) =>
    invoke<{ ok: boolean; out: string }>("basic.forceUsbSettings", { confirm }),
  basicReadDdr: () => invoke<{ ok: boolean; out: string }>("basic.readDdr"),
  basicReadPartition: (partition: string, destDir: string) =>
    invoke<{ ok: boolean; error?: string }>("basic.readPartition", { partition, destDir }),
  basicBackupGpt: (destDir: string) =>
    invoke<{ ok: boolean; error?: string }>("basic.backupGpt", { destDir }),
  basicXiaomiFlash: (args: { dir: string; clearData: boolean; lockBl: boolean; confirm: string; expectedProduct: string }) =>
    invoke<{ ok: boolean; started?: boolean; pending?: boolean; operation?: string; error?: string }>("basic.xiaomiFlash", args),
  basicStop: () =>
    invoke<{ ok: boolean; message?: string; error?: string }>("basic.stop"),
  basicEnableDiagPort: (confirm: string) =>
    invoke<{ ok: boolean; out: string }>("basic.enableDiagPort", { confirm }),
  ougaExtractPartition: (args: {
    source: string;
    outDir?: string;
    scheme?: string;
  }) => invoke<{ ok: boolean; error?: string; operationId?: number }>("ouga.extractPartition", args),

  // ── MCP registry list (read-only; mirrors the backend ToolRegistry) ──
  mcpListTools: () => invoke<McpToolsResult>("mcp.listTools"),
};
