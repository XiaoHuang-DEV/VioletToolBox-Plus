import { invoke } from "./bridge.ts";
import type { FsEntry } from "./fs.ts";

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
  batteryLevel: number;
  storageUsedPercent: number;
  storageUsed: string;
  storageTotal: string;
  memoryUsedPercent: number;
  memoryUsed: string;
  memoryTotal: string;
  // Raw fastboot getvar output kept alongside the normalized ADB fields so the
  // home status bar can show product / unlocked / current-slot verbatim.
  fastbootProduct: string;
  fastbootUnlocked: string;
  fastbootSlot: string;
}

export interface ToolStatus {
  name: string;
  available: boolean;
  resolvedPath: string | null;
  source: string | null;
  missingReason: string | null;
  hint: string;
  provisionable: boolean;
}

export interface ToolInstallResult {
  ok: boolean;
  name: string;
  operationId: number;
  fromCache: boolean;
  installDirectory: string;
  resolvedPaths: Record<string, string>;
}

export const EMPTY_DEVICE: DeviceInfo = {
  connected: false,
  // No device attached: every view derives the "not connected" label from the
  // `connected` flag, so this field stays an empty data value, not display text.
  connectionType: "",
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
  batteryLevel: 0,
  storageUsedPercent: 0,
  storageUsed: "0.00GB",
  storageTotal: "0GB",
  memoryUsedPercent: 0,
  memoryUsed: "0.00GB",
  memoryTotal: "0GB",
  fastbootProduct: "",
  fastbootUnlocked: "",
  fastbootSlot: "",
};

interface BatchReport {
  ok: boolean;
  total: number;
  success: number;
  failed: number;
  failedTargets: string[];
  items: { target: string; ok: boolean; error?: string }[];
  error?: string;
}

export interface McpToolInfo {
  name: string;
  destructive: boolean;
  confirm: string | null;
}

interface McpToolsResult {
  tools: McpToolInfo[];
  count: number;
  destructiveCount: number;
}

export interface AvbPublicKeyInfo {
  keyBits: number;
  sha256: string;
}

export interface AvbAnalyzeResult {
  ok: boolean;
  path: string;
  algorithm?: string;
  rollbackIndex?: number;
  flags?: number;
  mainKey: AvbPublicKeyInfo;
  chainKeys: Record<string, AvbPublicKeyInfo>;
  schemeHint: "oldScheme" | "needsAospRevert" | "unknown";
  schemeMessage: string;
}

/**
 * Acceptance result for a TWRP long-running operation. The host responds as soon
 * as the task is queued; completion is reported later through the `twrp.done`
 * event matched by `operationId`.
 */

export type VfMode = "adb" | "fastboot" | "none";

interface VfDevice {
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

interface VfTableResult {
  ok: boolean;
  mode: "adb" | "fastboot";
  serial: string;
  product: string;
  partitions: VfPartition[];
  error?: string;
  message?: string;
}

interface VfStartResult {
  ok: boolean;
  operationId?: number;
}

export interface VfScriptStep {
  index: number;
  line: number;
  action: "flash" | "erase" | "set_active" | "oem" | "unsupported";
  partition: string;
  image: string | null;
  imageMissing: boolean;
  validName: boolean;
  blocked: boolean;
  reason: string;
  crcList: boolean;
  raw: string;
}

interface VfScriptResult {
  ok: boolean;
  steps: VfScriptStep[];
  hasSetActiveA: boolean;
  hasOemLock: boolean;
  imagesDir: string;
  error?: string;
  message?: string;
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

export interface RomLinkOption {
  label: string;
  url: string;
  isPrimary: boolean;
}

interface RomDownloadLinkResult {
  links: string[];
  requestHeaders: Record<string, string>;
  resolveRoute: string;
  linkOptions: RomLinkOption[];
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
  // Extra reboot-style actions dispatched through the backend whitelist;
  // oem-edl and poweroff carry the confirm word the backend RequireConfirm gate expects.
  deviceExtraReboot: (mode: string, confirm?: string) =>
    invoke<{ ok: boolean; mode: string }>("device.extraReboot", {
      mode,
      ...(confirm ? { confirm } : {}),
    }),
  deviceSwitchSlot: (confirm: string) =>
    invoke<{ ok: boolean; previous: string; target: string }>("device.switchSlot", { confirm }),
  deviceWirelessConnect: (endpoint: string) =>
    invoke<{ ok: boolean; endpoint: string; detail: string; reason?: string; message?: string }>("device.wirelessConnect", { endpoint }),
  deviceList: () =>
    invoke<{ ok: boolean; adb: string[]; fastboot: string[] }>("device.list"),
  deviceSelect: (serial: string, transport: "adb" | "fastboot" = "adb") =>
    invoke<{ ok: boolean; serial: string | null; error?: string }>("device.select", { serial, transport }),
  deviceSaveInfo: () =>
    invoke<{ ok: boolean; cancelled?: boolean; path?: string }>("device.saveInfo"),
  noticeFetch: () =>
    invoke<{ ok: boolean; items?: { text: string; url?: string }[] }>("notice.fetch"),
  downgradePackageMetadata: (url: string) =>
    invoke<{
      ok: boolean;
      resolvedUrl?: string;
      metadata?: {
        model?: string;
        productName?: string;
        androidVersion?: string;
        versionName?: string;
        securityPatch?: string;
      };
      error?: string;
    }>("downgrade.packageMetadata", { url }),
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
    invoke<{
      adb: string;
      fastboot: string;
      /** Null when platform-tools lacks scrcpy.exe; absent on hosts that do not report it. */
      scrcpy?: string | null;
      /** EDL tools folder; null until the user supplies fh_loader.exe and QSaharaServer.exe. */
      toolsDir: string | null;
    }>("tool.paths"),
  toolStatuses: () => invoke<{ tools: ToolStatus[]; platform?: string }>("tool.statuses"),
  toolInstall: (name: string) => invoke<ToolInstallResult>("tool.install", { name }),
  toolInstallCancel: () =>
    invoke<{ ok: boolean; cancelled: boolean }>("tool.installCancel"),
  shellOpenExternal: (url: string) =>
    invoke<{ ok: boolean }>("shell.openExternal", { url }),
  shellOpenCmd: () => invoke<{ ok: boolean }>("shell.openCmd"),
  shellOpenDeviceManager: () => invoke<{ ok: boolean }>("shell.openDeviceManager"),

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
    invoke<RomDownloadLinkResult>("rom.downloadLink", args),

  // ── Resumable download ──
  downloadEngineStatus: () =>
    invoke<{ found: boolean; path: string | null }>("download.engineStatus"),
  downloadStart: (args: {
    url: string;
    outputDir?: string;
    outputPath?: string;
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
    autoReconnect?: boolean;
    titleFields?: { key: string; value?: string | null }[];
  }) => invoke<{ ok: boolean; error?: string }>("mirror.start", args),
  mirrorKeyEvent: (keycode: number) =>
    invoke<{ ok: boolean; keycode: number; label: string }>("mirror.keyEvent", { keycode }),
  mirrorScreenshot: (serial: string) =>
    invoke<{ ok: boolean; path?: string; error?: string }>("mirror.screenshot", { serial }),
  mirrorAutoReconnect: (enabled: boolean, params?: Record<string, unknown>) =>
    invoke<{ ok: boolean; enabled: boolean }>("mirror.autoReconnect", { enabled, params }),
  mirrorAutoMirror: (enabled: boolean, params?: Record<string, unknown>) =>
    invoke<{ ok: boolean; enabled: boolean }>("mirror.autoMirror", { enabled, params }),
  mirrorStop: () => invoke<{ ok: boolean; autoMirror?: boolean }>("mirror.stop"),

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
  vfParseScript: (file: string, slotA: boolean) =>
    invoke<VfScriptResult>("vf.parseScript", { file, slotA }),
  vfReplayScript: (args: {
    file: string;
    slotA: boolean;
    selected: number[];
    options: {
      wipeData: boolean;
      lockBl: boolean;
      switchSlotA: boolean;
      autoReboot: boolean;
      skipCrc: boolean;
    };
    confirm: string;
    serial?: string;
  }) => invoke<VfStartResult>("vf.replayScript", args),
  vfBackupBatch: (args: {
    destDir: string;
    extension: "img" | "bin";
    exportXml: boolean;
    includeFingerprint: boolean;
    serial?: string;
    partitions?: VfPartition[];
  }) => invoke<VfStartResult>("vf.backupBatch", args),
  vfStop: () => invoke<{ ok: boolean; cancelled: boolean }>("vf.stop"),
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
  edlFlashPreflight: (args: {
    port?: string;
    partitions: unknown[];
    imagesPath?: string;
    protectLun5?: boolean;
    autoReboot?: boolean;
    options?: { protectLun5?: boolean; autoReboot?: boolean; formatDataAfter?: boolean };
    storage?: "ufs" | "emmc";
    confirm?: string;
  }) => invoke<{
    ok: boolean;
    ready: boolean;
    errors: string[];
    warnings: string[];
    partitions: { name: string; ok: boolean; reason: string }[];
  }>("edl.flashPreflight", args),
  edlCloudLoaders: () =>
    invoke<{
      ok: boolean;
      loaders: {
        displayName: string;
        brandName: string;
        folderName: string;
        downloadUrl: string;
        requiresOplusPackage: boolean;
        sortOrder: number;
        loaderType: string;
        firehoseProfile: string;
        authType: string;
      }[];
    }>("edl.cloudLoaders"),
  edlCloudDownload: (args: {
    displayName: string;
    brandName: string;
    folderName: string;
    downloadUrl: string;
    requiresOplusPackage?: boolean;
    sortOrder?: number;
    loaderType?: string;
    firehoseProfile?: string;
    authType?: string;
  }) =>
    invoke<{
      ok: boolean;
      programmer: string;
      digest: string;
      sig: string;
      cacheDir: string;
      fromCache: boolean;
    }>("edl.cloudDownload", args),
  edlFlashSelected: (args: {
    port: string;
    partitions: unknown[];
    imagesPath?: string;
    xmls?: { name: string; path: string }[];
    options: { protectLun5: boolean; skipPatch?: boolean; autoReboot: boolean; formatDataAfter?: boolean };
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
  edlRebootToEdl: (port: string, storage?: "ufs" | "emmc") =>
    invoke<{ ok: boolean; error?: string } | null>("edl.rebootToEdl", { port, storage }),
  // Controlled misc exception: the backend builds the fixed 2048-byte image, backs the
  // original block up, writes, reads it back and rolls back on mismatch. Confirm word
  // MISC-REBOOT is re-checked server-side. Requires ADB + root.
  edlRebootToRecovery: (confirm: string) =>
    invoke<{ ok: boolean; command?: string; reason?: string; message?: string }>(
      "edl.rebootToRecovery",
      { confirm }
    ),
  edlRebootToFastbootd: (confirm: string) =>
    invoke<{ ok: boolean; command?: string; reason?: string; message?: string }>(
      "edl.rebootToFastbootd",
      { confirm }
    ),
  edlOcdtAnalyze: (input: string) =>
    invoke<{
      ok: boolean;
      error?: string;
      analysis: {
        version: number;
        dataOffset: number;
        dataLength: number;
        projectIds: number[];
        projectIdsMatch: boolean;
        projectIdEmpty: boolean;
        variant: string;
        fileType: string;
        matchedDevice: string | null;
        mtkNeedsOsig: boolean;
        hasOsig: boolean;
        osigVersion: number | null;
        osigDeviceId: string;
        osigMd5: string;
        hasTdcoCopy: boolean;
        hasRsaSignature: boolean;
        hasBackupOsig: boolean;
      };
    }>("edl.ocdt.analyze", { input }),
  edlOcdtGenerate: (args: {
    projId: number;
    size: "8mb" | "128kb";
    variant: string;
    strId?: string;
    osigFile?: string;
    destDir: string;
  }) => invoke<{ ok: boolean; error?: string; outputPath: string }>("edl.ocdt.generate", args),
  edlExportLogs: (destDir: string) =>
    invoke<{ ok: boolean; error?: string; outputPath: string; uiLines: number; commLines: number }>(
      "edl.exportLogs",
      { destDir }
    ),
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
      entries?: {
        name: string;
        compressedSize: number;
        uncompressedSize: number;
        compressionMethod: number;
      }[];
      metadata?: {
        model?: string;
        productName?: string;
        androidVersion?: string;
        versionName?: string;
        securityPatch?: string;
      } | null;
      error?: string;
    }>("payload.parse", { input }),
  payloadExtract: (args: {
    input: string;
    outDir?: string;
    names?: string[];
    entries?: string[];
  }) =>
    invoke<{ ok: boolean; error?: string; operationId?: number }>("payload.extract", args),
  payloadCancel: () => invoke<{ ok?: boolean; error?: string }>("payload.cancel"),
  transferCancel: () => invoke<{ ok: boolean; cancelled: boolean; message?: string }>("transfer.cancel"),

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
    aftersalesMode?: "fb" | "fbd" | "brick";
    abTargetSlot?: "a" | "b";
    expectedProduct?: string;
    partitions: { name: string; file: string; size?: number }[];
    confirm: string;
  }) => invoke<{ ok: boolean; error?: string; operationId?: number }>("ouga.flashStart", args),
  ougaCancel: () =>
    invoke<{ ok: boolean; cancelled: boolean; message?: string }>("ouga.cancel"),
  ougaFixFastbootD: (args: { dir?: string; images?: { name: string; file: string }[]; expectedProduct: string; confirm: string }) =>
    invoke<{
      ok: boolean;
      error?: string;
      operationId?: number;
      platform?: string;
      resolved?: string[];
    }>("ouga.fixFastbootD", args),
  ougaArbCheck: (args: { mode: "device" | "image"; image?: string }) =>
    invoke<{
      ok: boolean;
      deviceArb: number;
      firmwareArb: number;
      risk: boolean;
      reason: string;
      lines: string[];
      deviceNote?: string;
    }>("ouga.arbCheck", args),
  ougaAutoBrick: (args: { brand: string; series: string; device: string; confirm: string }) =>
    invoke<{ ok: boolean; error?: string; operationId?: number }>("ouga.autoBrick", args),
  toolsSuperMerge: (args: { imagesDir: string; superDef?: string; outputDir?: string }) =>
    invoke<{ ok: boolean; output: string; size: number; partitions: number; error?: string }>(
      "tools.superMerge",
      args
    ),
  toolsOfpExtract: (args: { file: string; outputDir?: string }) =>
    invoke<{
      ok: boolean;
      outputDir: string;
      keyTier: string | null;
      files: string[];
      count: number;
      error?: string;
    }>("tools.ofpExtract", args),
  toolsOpsExtract: (args: { file: string; outputDir?: string }) =>
    invoke<{
      ok: boolean;
      outputDir: string;
      mbox: string;
      files: string[];
      count: number;
      error?: string;
    }>("tools.opsExtract", args),
  toolsOfpSuperMerge: (args: { directory?: string; output: string; segments?: string[] }) =>
    invoke<{
      ok: boolean;
      output: string;
      segmentCount: number;
      size: number;
      sourceIsSparse: boolean;
      ntfsSparse: boolean;
      error?: string;
    }>("tools.ofpSuperMerge", args),
  toolsFlashScript: (args: {
    outputDir: string;
    setActiveSlot?: string;
    partitions: { name: string; file: string; slot?: string }[];
  }) =>
    invoke<{ ok: boolean; scriptPath: string; partitions: number; error?: string }>(
      "tools.flashScript",
      args
    ),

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

  // ── Backup assistant ──
  contactsExportVcf: (savePath: string) =>
    invoke<{ ok: boolean; count: number; error?: string }>("contacts.exportVcf", { savePath, confirm: "CONTACTS-EXPORT" }),

  // ── File transfer ──
  transferPush: (local: string, remote: string) =>
    invoke<{ ok: boolean; error?: string }>("transfer.push", { local, remote, confirm: "ADB-TRANSFER" }),
  transferPull: (remote: string, destDir: string) =>
    invoke<{ ok: boolean; error?: string }>("transfer.pull", { remote, destDir }),
  transferPushMany: (files: { local: string; remote?: string }[], remoteDir: string) =>
    invoke<{ ok: boolean; error?: string }>("transfer.pushMany", { files, remoteDir, confirm: "ADB-TRANSFER" }),
  transferPullMany: (remotes: string[], destDir: string) =>
    invoke<{ ok: boolean; error?: string }>("transfer.pullMany", { remotes, destDir }),

  // ── Device file browser ──
  fsRootProbe: () =>
    invoke<{ ok: boolean; root: boolean; detail: string }>("fs.rootProbe"),
  fsList: (path: string, root: boolean) =>
    invoke<{ ok: boolean; items: FsEntry[]; reason?: string; message?: string }>("fs.list", { path, root }),
  fsCreate: (parent: string, name: string, kind: "file" | "dir", root: boolean) =>
    invoke<{ ok: boolean; path?: string; reason?: string; message?: string }>("fs.create", {
      parent, name, kind, root, confirm: "ADB-TRANSFER",
    }),
  fsDelete: (parent: string, name: string, recursive: boolean, root: boolean) =>
    invoke<{ ok: boolean; path?: string; reason?: string; message?: string }>("fs.delete", {
      parent, name, recursive, root, confirm: "FS-DELETE",
    }),
  fsPreview: (path: string) =>
    invoke<{
      ok: boolean; name?: string; mime?: string; size?: number; data?: string;
      reason?: string; message?: string;
    }>("fs.preview", { path }),

  // ── App management ──
  appResolveNames: (packages: string[]) =>
    invoke<{ pkg: string; appName: string; version: string }[]>("app.resolveNames", { packages }),
  appRootInstall: (apk: string) =>
    invoke<{ ok: boolean; error?: string }>("app.rootInstall", { apk, confirm: "INSTALL-ROOT" }),
  appInstallApks: (files: string[], confirm: string) =>
    invoke<BatchReport>("app.installApks", { files, confirm }),
  appFreeze: (packages: string[], confirm: string) =>
    invoke<BatchReport>("app.freeze", { packages, confirm }),
  appUnfreeze: (packages: string[], confirm: string) =>
    invoke<BatchReport>("app.unfreeze", { packages, confirm }),
  appClearData: (packages: string[], confirm: string) =>
    invoke<BatchReport>("app.clearData", { packages, confirm }),
  appFreezeMiuiUpdater: (confirm: string) =>
    invoke<{ ok: boolean; detail?: string }>("app.freezeMiuiUpdater", { confirm }),
  appRestoreMiuiUpdater: (confirm: string) =>
    invoke<{ ok: boolean; detail?: string }>("app.restoreMiuiUpdater", { confirm }),

  // ── ROM catalog extras ──
  romLenovoQuery: (args: { sn?: string; mtm?: string }) =>
    invoke<{
      ok: boolean;
      items?: {
        name: string;
        url: string;
        note: string;
        password?: string;
        latestVersion?: string;
        platform?: string;
        matchedMtm?: string;
      }[];
      machine?: string;
      resolvedMtm?: string;
      error?: string;
    } | null>("rom.lenovoQuery", args),
  romLenovoPresets: () =>
    invoke<{ ok: boolean; presets?: { label: string; mtm: string }[] } | null>("rom.lenovoPresets"),
  romExtractPartition: (args: {
    packageType: string;
    brand: string;
    series: string;
    device: string;
    version: string;
    partition: string;
    saveDir: string;
  }) => invoke<{ ok: boolean; operationId?: number; error?: string }>("rom.extractPartition", args),
  romExtractCancel: () => invoke<{ ok: boolean }>("rom.extractCancel"),
  romLaunchDownloader: (name: "neko" | "ndm") =>
    invoke<{ ok: boolean; error?: string } | null>("rom.launchDownloader", { name }),
  romRepairNetwork: (confirm: string) =>
    invoke<{ ok: boolean; probe?: string | null; error?: string }>("rom.repairNetwork", { confirm }),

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

  // ── Offline ROOT patch (PATCH-02/04/05) ──
  // Planning is read-only; the run entries only touch local files, the two device
  // writes (patched image, auto-root) carry FLASH-BOOT / AUTOROOT and are re-checked
  // server-side.
  patchSchemes: () =>
    invoke<{
      ok: boolean;
      schemes: { manager: string; fileName: string; downloadUrl: string }[];
    }>("patch.schemes"),
  patchPlanOffline: (args: { sourceImage: string; scheme: string; kmi?: string }) =>
    invoke<{
      ok: boolean;
      scheme: string;
      partition: string;
      sourceImage: string;
      sourceSize: number;
      manager: { DisplayName: string; FileName: string; DownloadUrl: string };
      resourceOk: boolean;
      missing: string[];
      outputName: string;
      error?: string;
    }>("patch.planOffline", args),
  patchOfflineRun: (args: { sourceImage: string; scheme: string; kmi?: string }) =>
    invoke<{ ok: boolean; operationId?: number; error?: string }>("patch.offlineRun", args),
  patchGkiBuild: (args: {
    bootImage: string;
    kernel?: string;
    outputDir: string;
    patchDtb?: boolean;
    wantInitramfs?: boolean;
  }) => invoke<{ ok: boolean; outputPath: string; error?: string }>("patch.gkiBuild", args),
  patchFlashPatchedImage: (args: { patchedImage: string; partition: string; confirm: string }) =>
    invoke<{ ok: boolean; operationId?: number; error?: string }>("patch.flashPatchedImage", args),
  patchAutoRootProbe: () =>
    invoke<{
      ok: boolean;
      serial: string;
      brand: string;
      model: string;
      buildId: string;
      kernelVersion: string;
      kernel: {
        Major: number;
        Minor: number;
        PartitionName: string;
        onlyAlpha: boolean;
      } | null;
      kernelError: string;
      onePlus: boolean;
      error?: string;
    }>("patch.autoRootProbe"),
  patchAutoRootRun: (args: { scheme: string; confirm: string }) =>
    invoke<{ ok: boolean; operationId?: number; error?: string }>("patch.autoRootRun", args),
  rootDetectManager: () =>
    invoke<{
      ok: boolean;
      count: number;
      multiple: boolean;
      detected: { kind: string; label: string; installCommand: string }[];
      installCommand: string;
      error?: string;
    }>("root.detectManager"),
  // ── AVB offline analysis / re-sign ──
  avbAnalyze: (vbmetaPath: string) =>
    invoke<AvbAnalyzeResult>("avb.analyze", { input: vbmetaPath }),
  avbSign: (args: {
    mode: "nonChained" | "chained" | "aosp";
    images: Record<string, string>;
    outputDir?: string;
    useOriginalSalt?: boolean;
    keySelection?: number;
    keyFile?: string;
    confirm: string;
  }) =>
    invoke<{ ok: boolean; operationId?: number; outputDir?: string; error?: string }>(
      "avb.sign",
      args
    ),

  // ── MCP registry list (read-only; mirrors the backend ToolRegistry) ──
  mcpListTools: () => invoke<McpToolsResult>("mcp.listTools"),
  // Export the bundled Agent Skill folder as a zip chosen by the user.
  skillExport: () =>
    invoke<{ ok: boolean; cancelled?: boolean; path?: string; error?: string }>("skill.export"),
};
