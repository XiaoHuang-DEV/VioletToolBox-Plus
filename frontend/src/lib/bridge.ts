/**
 * C# <-> JS message bridge (WebView2).
 * JS: invoke("device.refresh") -> Promise<data>
 * C#: postMessage({id, ok, data|error}) replies; type:"event" pushes
 * unsolicited messages such as log lines.
 */

interface BridgeEnvelope {
  id?: number;
  method?: string;
  args?: unknown;
  ok?: boolean;
  data?: unknown;
  error?: string;
  type?: string;
}

interface Pending {
  resolve: (v: unknown) => void;
  reject: (e: Error) => void;
}

const pending = new Map<number, Pending>();
let idSeq = 0;
const eventListeners = new Set<(event: BridgeEnvelope) => void>();

// Long tasks (EDL flash/backup, OPPO flash, Payload unpack, root install, etc.)
// can run well past 30s, so they get a relaxed budget to keep the invoke from
// killing a still-running backend operation.
const SHORT_TIMEOUT_MS = 30_000;
// Large ROM folders can spend well over ten minutes in decrypt/merge. Keep the
// pending call alive for two hours; explicit cancel remains available.
const LONG_TIMEOUT_MS = 2 * 60 * 60_000;
const LONG_OPS = new Set([
  "edl.enterFirehose",
  // Device commands run with backend-side timeouts (60s/1800s); wait for the real result.
  "cmd.exec",
  // Preflight hashes package files listed in all_files_checksum.txt.
  "edl.flashPreflight",
  "edl.cloudLoaders",
  "edl.cloudDownload",
  // Downloads, verifies and extracts a runtime tool archive.
  "tool.install",
  "edl.readTable",
  "edl.backupPartitions",
  "edl.flashSelected",
  "edl.erasePartitions",
  "edl.flashRom",
  "edl.writeGpt",
  "edl.slotRead",
  "edl.slotSwitch",
  "edl.readVersionInfo",
  "edl.factoryReset",
  "edl.backupGpt",
  "edl.backupModemFingerprint",
  "edl.rebootToRecovery",
  "edl.rebootToFastbootd",
  "edl.forceOem",
  "edl.formatLun",
  "ouga.flashStart",
  "ouga.fixFastbootD",
  "ouga.autoBrick",
  "ouga.unpackPayload",
  "ouga.extractPartition",
  "ouga.loadImageFolder",
  "ouga.loadAfterSalesFolder",
  "tools.superMerge",
  "tools.ofpExtract",
  "tools.opsExtract",
  "tools.ofpSuperMerge",
  "basic.readPartition",
  "basic.backupGpt",
  "basic.xiaomiFlash",
  "vf.readTable",
  "vf.readPartitions",
  "vf.backupGpt",
  "vf.writeSelected",
  "vf.eraseSelected",
  "vf.loadRomFile",
  "vf.loadRomFolder",
  "payload.parse",
  "payload.extract",
  "module.hiddenRoot",
  "module.install",
  "module.installDetectApps",
  "app.rootInstall",
  "app.installApks",
  "app.freeze",
  "app.unfreeze",
  "app.clearData",
  "app.freezeMiuiUpdater",
  "app.restoreMiuiUpdater",
  "contacts.exportVcf",
  "repair.run",
  "patch.gkiBuild",
  "downgrade.packageMetadata",
  "rom.repairNetwork",
  // Local XML parsing can take a while on large Oplus rawprogram sets.
  "edl.parseXml",
  // Catalog/version handlers await the ROM HTTP API synchronously (client
  // timeout 60s); the 30s short budget would reject before the host responds
  // on a slow network, so they keep the long budget as a safety ceiling.
  "rom.series",
  "rom.devices",
  "rom.versions",
  "rom.downloadLink",
  "rom.lenovoQuery",
  "repair.catalog.series",
  "repair.catalog.devices",
  // Download zone catalog also awaits the ROM HTTP API on the host (60s client
  // timeout); keep it on the long budget alongside the other catalog handlers.
  "downloadZone.fetchList",
]);

/**
 * Whether a bridge method must keep its pending invoke alive under the long
 * budget instead of the 30s short timeout.
 */
export function isLongOp(method: string): boolean {
  return LONG_OPS.has(method);
}

type WebviewHost = {
  postMessage: (m: unknown) => void;
  addEventListener: (t: string, h: (e: { data: unknown }) => void) => void;
};

type BridgeWindow = Window & {
  chrome?: { webview?: WebviewHost };
  invokeCSharpAction?: (payload: string) => void;
  __violetBridgeInstalled?: boolean;
  __violetDispatch?: (envelope: unknown) => void;
};

function hostWindow(): BridgeWindow | undefined {
  if (typeof window === "undefined") return undefined;
  return window as BridgeWindow;
}

function webview(): WebviewHost | undefined {
  const w = hostWindow();
  const host = w?.chrome?.webview;
  if (!w || !host || typeof host.postMessage !== "function") return undefined;
  return host;
}

function postToHost(msg: unknown) {
  const wv = webview();
  if (!wv) {
    console.warn("[bridge] WebView host not available", msg);
    return;
  }
  wv.postMessage(msg);
}

function handleHostMessage(data: unknown): void {
  const msg = data as BridgeEnvelope | null | undefined;
  if (!msg) return;
  if (typeof msg.id === "number" && pending.has(msg.id)) {
    const p = pending.get(msg.id)!;
    pending.delete(msg.id);
    if (msg.ok) p.resolve(msg.data);
    else p.reject(new Error(msg.error || "host error"));
    return;
  }
  if (msg.type === "event") {
    eventListeners.forEach((h) => h(msg));
  }
}

/**
 * Installs the host bridge as soon as the bundle loads. WebView2 already exposes
 * window.chrome.webview at document start; WKWebView only injects the global
 * invokeCSharpAction function at document start and its post-navigation shim
 * would arrive after top-level module code has already registered requests.
 * Registering here covers both hosts and keeps the native WebView2 contract.
 */
function installHostBridge(): void {
  const w = hostWindow();
  if (!w || w.__violetBridgeInstalled) return;

  const native = w.chrome?.webview;
  if (native && typeof native.postMessage === "function") {
    // WebView2 exposes the complete chrome.webview contract natively.
    w.__violetBridgeInstalled = true;
    return;
  }
  if (typeof w.invokeCSharpAction !== "function") return;

  const listeners = new Set<(event: { data: unknown }) => void>();
  const host: WebviewHost = {
    postMessage: (message: unknown) => {
      w.invokeCSharpAction!(JSON.stringify(message));
    },
    addEventListener: (type: string, handler: (event: { data: unknown }) => void) => {
      if (type === "message") listeners.add(handler);
    },
  };

  w.chrome = w.chrome ?? {};
  w.chrome.webview = host;
  w.__violetDispatch = (envelope: unknown) => {
    listeners.forEach((listener) => listener({ data: envelope }));
  };
  w.__violetBridgeInstalled = true;
}

installHostBridge();

export function invoke<T = unknown>(method: string, args?: unknown): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const id = ++idSeq;
    const timeoutMs = LONG_OPS.has(method) ? LONG_TIMEOUT_MS : SHORT_TIMEOUT_MS;

    const settle = (fn: () => void) => {
      clearTimeout(timer);
      fn();
    };

    pending.set(id, {
      resolve: (v) => settle(() => resolve(v as T)),
      reject: (e) => settle(() => reject(e)),
    });
    postToHost({ id, method, args });

    const timer = setTimeout(() => {
      if (pending.has(id)) {
        pending.delete(id);
        reject(new Error(`bridge timeout: ${method}`));
      }
    }, timeoutMs);
  });
}

export function onHostEvent(handler: (event: BridgeEnvelope) => void): () => void {
  eventListeners.add(handler);
  return () => eventListeners.delete(handler);
}

export function isBridgeAvailable(): boolean {
  return !!webview();
}

const host = webview();
if (host) {
  host.addEventListener("message", (e: { data: unknown }) => {
    handleHostMessage(e.data);
  });
}
