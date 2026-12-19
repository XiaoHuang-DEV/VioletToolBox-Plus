import { useCallback, useEffect, useState } from "react";
import { Button, Card, Chip, Input, Label, ListBox, ProgressBar, Select, TextField } from "@heroui/react";
import {
  RefreshCw,
  Smartphone,
  BatteryMedium,
  HardDrive,
  MemoryStick,
  Power,
  Terminal,
  Cable,
  Shield,
  Usb,
  CircleAlert,
  Wifi,
  ArrowLeftRight,
  Save,
  BookOpen,
  ListChecks,
} from "lucide-react";
import { api, DeviceInfo, EMPTY_DEVICE } from "../lib/api";
import { clampPercent } from "../lib/percent";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { oppositeSlot, formatWirelessEndpoint } from "../lib/homeTools";
import { userMessage } from "../lib/userMessage";
import { useI18n, type I18nKey } from "../i18n";

const REBOOT_MODES: { mode: string; labelKey: I18nKey; icon: typeof Power; variant: "primary" | "secondary" }[] = [
  { mode: "system", labelKey: "home.reboot.system", icon: Power, variant: "primary" },
  { mode: "fastboot", labelKey: "home.reboot.fastboot", icon: Terminal, variant: "secondary" },
  { mode: "fastbootd", labelKey: "home.reboot.fastbootd", icon: Cable, variant: "secondary" },
  { mode: "recovery", labelKey: "home.reboot.recovery", icon: Shield, variant: "secondary" },
];

// Extra reboot-style actions dispatched through the backend whitelist. The two
// destructive entries carry the confirm word the backend RequireConfirm gate
// expects; sideload needs no confirmation.
const EXTRA_REBOOTS: { key: string; labelKey: I18nKey; confirm?: string }[] = [
  { key: "sideload", labelKey: "home.extraReboot.sideload", confirm: undefined },
  { key: "oem-edl", labelKey: "home.extraReboot.oemEdl", confirm: "OEM-EDL" },
  { key: "poweroff", labelKey: "home.extraReboot.poweroff", confirm: "POWEROFF" },
];

// Controlled misc exception (EDL-13/14): the backend writes a fixed 2048-byte
// bootloader_message image to misc, preceded by a dd backup and followed by a
// byte-level read-back; any mismatch rolls the original block back. Only ADB +
// root can reach it, so these entries stay separate from the plain reboot list.
const MISC_REBOOTS: { key: "recovery" | "fastbootd"; labelKey: I18nKey }[] = [
  { key: "recovery", labelKey: "home.miscReboot.recovery" },
  { key: "fastbootd", labelKey: "home.miscReboot.fastbootd" },
];

const TUTORIAL_URL = "https://violettool.top/";

type ToolMessage = { kind: "error" | "success"; text: string };

export default function Home() {
  const { t } = useI18n();
  const [dev, setDev] = useState<DeviceInfo>(EMPTY_DEVICE);
  const [loading, setLoading] = useState(false);
  const [refreshError, setRefreshError] = useState<string | null>(null);
  const [rebootError, setRebootError] = useState<string | null>(null);
  const [miscBusy, setMiscBusy] = useState(false);
  const [miscMessage, setMiscMessage] = useState<ToolMessage | null>(null);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);

  // Wireless debug (adb tcpip -> adb connect)
  const [wifiIp, setWifiIp] = useState("");
  const [wifiPort, setWifiPort] = useState("5555");
  const [wifiBusy, setWifiBusy] = useState(false);
  const [wifiMessage, setWifiMessage] = useState<ToolMessage | null>(null);

  // Fastboot A/B slot switch
  const [slotBusy, setSlotBusy] = useState(false);
  const [slotMessage, setSlotMessage] = useState<ToolMessage | null>(null);

  // Multi-device inventory (device.list, read-only)
  const [deviceList, setDeviceList] = useState<{ adb: string[]; fastboot: string[] }>({
    adb: [],
    fastboot: [],
  });
  const [selectedDeviceId, setSelectedDeviceId] = useState<string>("");
  const [listMessage, setListMessage] = useState<ToolMessage | null>(null);
  const [listError, setListError] = useState<string | null>(null);

  // Save device info snapshot
  const [saveBusy, setSaveBusy] = useState(false);
  const [saveMessage, setSaveMessage] = useState<ToolMessage | null>(null);

  const refresh = useCallback(async () => {
    setLoading(true);
    setRefreshError(null);
    try {
      setDev(await api.deviceRefresh());
    } catch {
      setDev(EMPTY_DEVICE);
      setRefreshError(t("home.error.refreshFailed"));
    } finally {
      setLoading(false);
    }
  }, [t]);

  // device.list is read-only and independent of the refresh probe; reload it
  // alongside the manual refresh so the inventory stays honest.
  const loadDeviceList = useCallback(async () => {
    setListError(null);
    try {
      const r = await api.deviceList();
      if (r.ok) {
        setDeviceList({ adb: r.adb ?? [], fastboot: r.fastboot ?? [] });
      }
    } catch (e) {
      setListError(t("home.error.listFailed", { error: userMessage((e as Error).message) }));
    }
  }, [t]);

  useEffect(() => {
    // refresh is shared with the manual retry button; the effect performs the
    // initial device load, and loading/error state tracks that async request.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    refresh();
    void loadDeviceList();
  }, [refresh, loadDeviceList]);

  const reboot = async (mode: string) => {
    setRebootError(null);
    try {
      await api.deviceReboot(mode);
    } catch (e) {
      setRebootError(t("home.error.rebootFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const runExtraReboot = async (key: string, confirm?: string) => {
    setRebootError(null);
    try {
      await api.deviceExtraReboot(key, confirm);
    } catch (e) {
      setRebootError(t("home.error.commandFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const runMiscReboot = async (key: "recovery" | "fastbootd") => {
    setRebootError(null);
    setMiscMessage(null);
    setMiscBusy(true);
    try {
      const r =
        key === "recovery"
          ? await api.edlRebootToRecovery("MISC-REBOOT")
          : await api.edlRebootToFastbootd("MISC-REBOOT");
      if (r?.ok) {
        setMiscMessage({ kind: "success", text: t("home.misc.ok") });
      } else {
        setMiscMessage({ kind: "error", text: userMessage(r?.message) || userMessage(r?.reason) || t("home.misc.failed") });
      }
    } catch (e) {
      setMiscMessage({ kind: "error", text: t("home.misc.failedDetail", { error: userMessage((e as Error).message) }) });
    } finally {
      setMiscBusy(false);
    }
  };

  const onMiscRebootChange = (key: string) => {
    const entry = MISC_REBOOTS.find((e) => e.key === key);
    if (!entry) return;
    const target = entry.key === "recovery" ? "Recovery" : "FastbootD";
    const img = entry.key === "recovery" ? "boot-recovery" : "boot-fastboot";
    setConfirmState({
      title: t("home.misc.dialogTitle", { target }),
      description: t("home.misc.dialogDesc", { img, target }),
      confirmText: "MISC-REBOOT",
      confirmLabel: t("common.confirm"),
      action: () => void runMiscReboot(entry.key),
    });
  };

  const onExtraRebootChange = (key: string) => {
    if (!key) return;
    const entry = EXTRA_REBOOTS.find((e) => e.key === key);
    if (!entry) return;
    if (entry.confirm) {
      setConfirmState({
        title: entry.key === "oem-edl" ? t("home.extraReboot.oemEdl") : t("home.extraReboot.poweroff"),
        description:
          entry.key === "oem-edl"
            ? t("home.extraReboot.oemEdlDesc", { phrase: entry.confirm })
            : t("home.extraReboot.poweroffDesc", { phrase: entry.confirm }),
        confirmText: entry.confirm,
        confirmLabel: t("common.confirm"),
        action: () => void runExtraReboot(entry.key, entry.confirm),
      });
      return;
    }
    void runExtraReboot(entry.key);
  };

  // ── Wireless debug ──
  const connectWireless = async () => {
    const endpoint = formatWirelessEndpoint(wifiIp, wifiPort);
    if (!endpoint) {
      setWifiMessage({ kind: "error", text: t("home.wireless.ipRequired") });
      return;
    }
    setWifiBusy(true);
    setWifiMessage(null);
    try {
      const r = await api.deviceWirelessConnect(endpoint);
      if (!r.ok) {
        const detail = userMessage(r.message) || r.reason || t("home.unknown");
        setWifiMessage({ kind: "error", text: t("home.wireless.connectFailed", { error: detail }) });
        return;
      }
      setWifiMessage({ kind: "success", text: t("home.wireless.connected", { endpoint: r.endpoint }) });
    } catch (e) {
      setWifiMessage({ kind: "error", text: t("home.wireless.connectFailed", { error: userMessage((e as Error).message) }) });
    } finally {
      setWifiBusy(false);
    }
  };

  // ── Fastboot A/B slot switch: backend re-reads current-slot and validates;
  // the UI only shows the hint and passes the SWITCH-SLOT confirm word. ──
  const currentSlot = (dev.fastbootSlot || dev.abPartition || "").replace(/^slot-/, "").trim();
  const targetSlot = oppositeSlot(currentSlot);

  const doSwitchSlot = async () => {
    setSlotBusy(true);
    setSlotMessage(null);
    try {
      const r = await api.deviceSwitchSlot("SWITCH-SLOT");
      setSlotMessage({
        kind: "success",
        text: t("home.slot.switched", { from: r.previous.toUpperCase(), to: r.target.toUpperCase() }),
      });
      await refresh();
    } catch (e) {
      setSlotMessage({ kind: "error", text: t("home.slot.failed", { error: userMessage((e as Error).message) }) });
    } finally {
      setSlotBusy(false);
    }
  };

  const askSwitchSlot = () => {
    if (!targetSlot) {
      setSlotMessage({ kind: "error", text: t("home.slot.notAb") });
      return;
    }
    setConfirmState({
      title: t("home.slot.dialogTitle"),
      description: t("home.slot.dialogDesc", { current: currentSlot.toUpperCase(), target: targetSlot.toUpperCase() }),
      confirmText: "SWITCH-SLOT",
      confirmLabel: t("home.slot.confirmLabel"),
      action: () => void doSwitchSlot(),
    });
  };

  // ── Multi-device inventory ──
  const listEntries = [
    ...deviceList.adb.map((s) => ({ id: `adb:${s}`, label: `ADB · ${s}`, serial: s })),
    ...deviceList.fastboot.map((s) => ({ id: `fb:${s}`, label: `Fastboot · ${s}`, serial: s })),
  ];

  const onPickDevice = async (key: string) => {
    const entry = listEntries.find((e) => e.id === key);
    if (!entry) return;
    setSelectedDeviceId(key);
    // Only an ADB serial can be routed; fastboot entries stay copy-only until
    // the fastboot paths get the same treatment.
    if (key.startsWith("adb:")) {
      try {
        const r = await api.deviceSelect(entry.serial);
        if (!r.ok) {
          setListMessage({ kind: "error", text: userMessage(r.error) || t("home.inventory.selectFailed") });
          return;
        }
      } catch (e) {
        setListMessage({ kind: "error", text: t("home.inventory.selectFailed", { error: userMessage((e as Error).message) }) });
        return;
      }
    }
    try {
      await navigator.clipboard.writeText(entry.serial);
      setListMessage({ kind: "success", text: t("home.inventory.copied", { serial: entry.serial }) });
    } catch {
      setListMessage({ kind: "success", text: t("home.inventory.selected", { label: entry.label }) });
    }
  };

  // ── Save device info snapshot ──
  const saveInfo = async () => {
    setSaveBusy(true);
    setSaveMessage(null);
    try {
      const r = await api.deviceSaveInfo();
      if (r.cancelled) return;
      if (r.ok && r.path) {
        setSaveMessage({ kind: "success", text: t("home.save.saved", { path: r.path }) });
      } else {
        setSaveMessage({ kind: "error", text: t("home.save.failedNoPath") });
      }
    } catch (e) {
      setSaveMessage({ kind: "error", text: t("home.save.failed", { error: userMessage((e as Error).message) }) });
    } finally {
      setSaveBusy(false);
    }
  };

  const openTutorial = async () => {
    try {
      await api.shellOpenExternal(TUTORIAL_URL);
    } catch (e) {
      setSaveMessage({ kind: "error", text: t("home.tutorial.openFailed", { error: userMessage((e as Error).message) }) });
    }
  };

  const statusColor: "default" | "success" | "warning" =
    !dev.connected ? "default" : dev.connectionType === "EDL" ? "warning" : "success";

  const storagePercent = clampPercent(Number(dev.storageUsedPercent) || 0);
  const memoryPercent = clampPercent(Number(dev.memoryUsedPercent) || 0);

  // Before the C# df value fills in, storageTotal stays "0GB": render an honest placeholder, not a fake progress bar.
  const storageMissing = !dev.storageTotal || dev.storageTotal === "0GB";
  const memoryMissing = !dev.memoryTotal || dev.memoryTotal === "0GB";

  const isFastboot = dev.connected && dev.connectionType === "Fastboot";

  const infoRows: [string, string][] = [
    [t("home.info.serial"), dev.serial || "—"],
    [t("home.info.deviceName"), dev.deviceName || "—"],
    [t("home.info.deviceCode"), dev.deviceCode || "—"],
    [t("home.info.android"), dev.androidVersion || "—"],
    [t("home.info.unlock"), dev.unlockStatus || "—"],
    [t("home.info.version"), dev.versionInfo || "—"],
    [t("home.info.kernel"), dev.kernelVersion || "—"],
    [t("home.info.buildDate"), dev.buildDate || "—"],
    [t("home.info.abPartition"), dev.abPartition || "—"],
    [t("home.info.cpuVendor"), dev.cpuVendor || "—"],
    [t("home.info.cpuCode"), dev.cpuCode || "—"],
    [t("home.info.cpuName"), dev.cpuName || "—"],
    [t("home.info.os"), dev.os || "—"],
    [t("home.info.selinux"), dev.selinux || "—"],
  ];

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      <header className="mb-4 flex flex-wrap items-start justify-between gap-4">
        <div className="min-w-0">
          <h1 className="page-title">{t("nav.home")}</h1>
          <p className="page-subtitle">{t("home.subtitle")}</p>
        </div>
        <div className="flex shrink-0 items-center gap-2.5">
          <Chip color={statusColor} variant="soft" size="md">
            {dev.connected ? dev.connectionType : t("home.chip.disconnected")}
          </Chip>
          <Button
            variant="secondary"
            size="sm"
            onPress={() => {
              if (!loading) {
                void refresh();
                void loadDeviceList();
              }
            }}
          >
            <RefreshCw size={14} className={loading ? "animate-spin" : ""} />
            {loading ? t("home.button.refreshing") : t("home.button.refresh")}
            <span aria-live="polite" className="sr-only">
              {loading ? t("home.aria.refreshing") : ""}
            </span>
          </Button>
        </div>
      </header>

      {refreshError ? (
        <div className="mb-4 flex items-center gap-2 rounded-xl border border-danger/20 bg-danger/5 px-3.5 py-2.5 text-[12px] text-danger">
          <CircleAlert size={14} className="shrink-0" />
          <span>{refreshError}</span>
        </div>
      ) : null}

      <div className="grid gap-3 min-[1180px]:grid-cols-[minmax(0,1.55fr)_minmax(320px,0.75fr)]">
        <Card>
          <Card.Header className="flex flex-row items-start justify-between gap-4">
            <div>
              <h2 className="card__title">{t("home.card.deviceStatus")}</h2>
              <Card.Description>{t("home.card.deviceStatusDesc")}</Card.Description>
            </div>
            <span className="flex items-center gap-1.5 text-[12px] font-medium text-foreground/45">
              <span
                className={`h-1.5 w-1.5 rounded-full ${
                  dev.connected ? "bg-success" : "bg-foreground/25"
                }`}
              />
              {dev.connected ? t("home.status.online") : t("home.status.offline")}
            </span>
          </Card.Header>

          <Card.Content className="flex flex-1 flex-col">
            {dev.connected ? (
              <div className="flex items-start gap-4">
                <div className="grid h-14 w-14 shrink-0 place-items-center rounded-2xl bg-accent/10 text-accent">
                  <Smartphone size={27} strokeWidth={1.7} />
                </div>
                <div className="min-w-0 pt-0.5">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="truncate text-[18px] font-semibold tracking-tight">
                      {dev.deviceName || t("home.device.connectedName")}
                    </span>
                  </div>
                  <p className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-1 text-[12px] text-foreground/50">
                    <span>
                      {t("home.device.serialLabel")}{" "}
                      <span className="mono-data text-foreground/70">{dev.serial || "—"}</span>
                    </span>
                    <span className="h-3 w-px bg-foreground/15" />
                    <span>{t("home.device.android", { version: dev.androidVersion || t("home.unknown") })}</span>
                    {dev.deviceCode ? (
                      <>
                        <span className="h-3 w-px bg-foreground/15" />
                        <span>{dev.deviceCode}</span>
                      </>
                    ) : null}
                  </p>
                  {isFastboot ? (
                    <div className="mt-2 flex flex-wrap gap-1.5">
                      <Chip size="sm" variant="soft" color="accent">
                        product: {dev.fastbootProduct || "—"}
                      </Chip>
                      <Chip size="sm" variant="soft" color="accent">
                        unlocked: {dev.unlockStatus || dev.fastbootUnlocked || "—"}
                      </Chip>
                      <Chip size="sm" variant="soft" color="accent">
                        current-slot: {dev.fastbootSlot || dev.abPartition || "—"}
                      </Chip>
                    </div>
                  ) : null}
                </div>
              </div>
            ) : (
              <div className="flex flex-col gap-3 pb-1">
                <div className="flex items-center gap-3">
                  <div className="grid h-10 w-10 shrink-0 place-items-center rounded-xl bg-foreground/5 text-foreground/40">
                    <Usb size={19} />
                  </div>
                  <div>
                    <p className="text-[13.5px] font-medium text-foreground/80">
                      {t("home.empty.waiting")}
                    </p>
                    <p className="mt-0.5 text-[12px] text-muted">
                      {t("home.empty.hint")}
                    </p>
                  </div>
                </div>
                <div className="grid gap-3 border-t border-[var(--border)] pt-3 text-[12px] text-muted sm:grid-cols-3">
                  {[
                    [t("home.steps.connect"), t("home.steps.connectDesc")],
                    [t("home.steps.debug"), t("home.steps.debugDesc")],
                    [t("home.steps.refresh"), t("home.steps.refreshDesc")],
                  ].map(([title, hint]) => (
                    <div key={title}>
                      <p className="font-medium text-foreground/65">{title}</p>
                      <p className="mt-0.5 leading-relaxed">{hint}</p>
                    </div>
                  ))}
                </div>
              </div>
            )}

            <div className="grid flex-1 auto-rows-fr grid-cols-1 gap-4 border-t border-[var(--border)] pt-4 sm:grid-cols-4 sm:gap-0 sm:divide-x sm:divide-[var(--border)]">
              <div className="flex flex-col justify-center sm:pr-4">
                <p className="metric-label flex items-center gap-1.5">
                  <BatteryMedium size={13} /> {t("home.metric.battery")}
                </p>
                <div className="mt-2 flex items-baseline gap-1">
                  <span className="metric-value">{dev.connected ? dev.batteryTemp : "—"}</span>
                  {dev.connected ? (
                    <span className="text-[12px] text-foreground/45">℃</span>
                  ) : null}
                </div>
                <p className="mt-1 text-[12px] text-foreground/40">
                  {dev.connected ? t("home.metric.liveTemp") : t("home.metric.readAfterConnect")}
                </p>
              </div>

              <div className="flex flex-col justify-center sm:px-4">
                <p className="metric-label flex items-center gap-1.5">
                  <HardDrive size={13} /> {t("home.metric.storage")}
                </p>
                <div className="mt-2">
                  <span className="metric-value">
                    {storageMissing ? "—" : `${storagePercent.toFixed(1)}%`}
                  </span>
                </div>
                {storageMissing ? (
                  <p className="mt-1 text-[12px] text-foreground/40">{t("home.metric.readAfterConnect")}</p>
                ) : (
                  <>
                    <p className="mt-1 text-[12px] text-foreground/40">
                      {dev.storageUsed} / {dev.storageTotal}
                    </p>
                    <ProgressBar
                      value={storagePercent}
                      color="accent"
                      size="sm"
                      className="mt-2.5"
                    />
                  </>
                )}
              </div>

              <div className="flex flex-col justify-center sm:px-4">
                <p className="metric-label flex items-center gap-1.5">
                  <MemoryStick size={13} /> {t("home.metric.memory")}
                </p>
                <div className="mt-2">
                  <span className="metric-value">
                    {memoryMissing ? "—" : `${memoryPercent.toFixed(1)}%`}
                  </span>
                </div>
                {memoryMissing ? (
                  <p className="mt-1 text-[12px] text-foreground/40">{t("home.metric.readAfterConnect")}</p>
                ) : (
                  <>
                    <p className="mt-1 text-[12px] text-foreground/40">
                      {dev.memoryUsed} / {dev.memoryTotal}
                    </p>
                    <ProgressBar
                      value={memoryPercent}
                      color="warning"
                      size="sm"
                      className="mt-2.5"
                    />
                  </>
                )}
              </div>

              <div className="flex flex-col justify-center sm:pl-4">
                <p className="metric-label flex items-center gap-1.5">
                  <Shield size={13} /> {t("home.metric.security")}
                </p>
                <div className="mt-2 min-w-0">
                  <span className="block truncate text-[14px] font-semibold" title={dev.selinux || ""}>
                    {dev.connected ? dev.selinux || t("home.unknown") : "—"}
                  </span>
                </div>
                <p className="mt-1 text-[12px] text-foreground/40">
                  {dev.connected ? t("home.metric.selinux") : t("home.metric.readAfterConnect")}
                </p>
              </div>
            </div>
          </Card.Content>
        </Card>

        <Card className="flex flex-col">
          <Card.Header className="flex flex-row items-start justify-between gap-4">
            <div>
              <h2 className="card__title">{t("home.card.quickActions")}</h2>
              <Card.Description>{t("home.card.quickActionsDesc")}</Card.Description>
            </div>
          </Card.Header>

          <Card.Content className="flex flex-1 flex-col gap-3">
            <div className="grid grid-cols-2 gap-2 min-[760px]:grid-cols-4 min-[1180px]:grid-cols-2">
              {REBOOT_MODES.map((m) => {
                const Icon = m.icon;
                return (
                  <Button
                    key={m.mode}
                    variant={m.variant}
                    size="md"
                    className="h-10 w-full justify-center gap-2 px-3 text-[12.5px]"
                    onPress={() => reboot(m.mode)}
                  >
                    <Icon size={14} />
                    {t(m.labelKey)}
                  </Button>
                );
              })}
            </div>

            <div className="flex min-w-0 flex-col gap-1.5">
              <Label className="text-[12px] text-foreground/50">{t("home.label.moreReboot")}</Label>
              <Select
                value=""
                onChange={(k) => onExtraRebootChange(String(k ?? ""))}
                placeholder={t("home.placeholder.extraReboot")}
                fullWidth
                className="text-[12.5px]"
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    {EXTRA_REBOOTS.map((e) => (
                      <ListBox.Item key={e.key} id={e.key}>
                        {t(e.labelKey)}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
            </div>

            <div className="flex min-w-0 flex-col gap-1.5">
              <Label className="text-[12px] text-foreground/50">{t("home.label.miscReboot")}</Label>
              <Select
                value=""
                onChange={(k) => onMiscRebootChange(String(k ?? ""))}
                placeholder={t("home.placeholder.miscReboot")}
                fullWidth
                isDisabled={miscBusy}
                className="text-[12.5px]"
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    {MISC_REBOOTS.map((e) => (
                      <ListBox.Item key={e.key} id={e.key}>
                        {t(e.labelKey)}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
              {miscBusy ? (
                <p className="text-[12px] leading-relaxed text-foreground/50">
                  {t("home.misc.busyHint")}
                </p>
              ) : null}
              {miscMessage ? (
                <p
                  className={`text-[12px] leading-relaxed ${
                    miscMessage.kind === "error" ? "text-danger" : "text-success"
                  }`}
                >
                  {miscMessage.text}
                </p>
              ) : null}
            </div>

            {rebootError ? (
              <p className="text-[12px] leading-relaxed text-danger">{rebootError}</p>
            ) : null}

            <div className="mt-auto border-t border-[var(--border)] pt-3">
              <p className="mb-2 text-[12px] leading-relaxed text-foreground/45">
                {t("home.edl.hint")}
              </p>
              <Button
                variant="danger"
                size="md"
                fullWidth
                className="justify-start gap-2"
                onPress={() => reboot("edl")}
              >
                <Terminal size={14} />
                {t("home.button.edl")}
              </Button>
            </div>
          </Card.Content>
        </Card>
      </div>

      {/* Connection tools: wireless debug, slot switch, device inventory, info snapshot */}
      <Card className="mt-3">
        <Card.Header className="flex flex-row items-start justify-between gap-4">
          <div>
            <h2 className="card__title">{t("home.card.connection")}</h2>
            <Card.Description>{t("home.card.connectionDesc")}</Card.Description>
          </div>
        </Card.Header>
        <Card.Content className="grid gap-3 sm:grid-cols-2">
          {/* Wired-to-wireless debug */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <Wifi size={15} className="text-accent" /> {t("home.wireless.title")}
            </p>
            <div className="grid grid-cols-[minmax(0,1fr)_6rem_auto] items-end gap-2">
              <div className="flex min-w-0 flex-col gap-1">
                <Label>{t("home.wireless.ipLabel")}</Label>
                <TextField value={wifiIp} onChange={setWifiIp}>
                  <Input placeholder="192.168.1.10" aria-label={t("home.wireless.ipLabel")} />
                </TextField>
              </div>
              <div className="flex min-w-0 flex-col gap-1">
                <Label>{t("home.wireless.portLabel")}</Label>
                <TextField value={wifiPort} onChange={setWifiPort}>
                  <Input placeholder="5555" aria-label={t("home.wireless.portLabel")} />
                </TextField>
              </div>
              <Button
                variant="primary"
                size="md"
                className="shrink-0"
                onPress={connectWireless}
                isPending={wifiBusy}
                isDisabled={wifiBusy}
              >
                <Wifi size={14} />
                {t("home.wireless.connect")}
              </Button>
            </div>
            {wifiMessage ? (
              <p className={`text-[12px] leading-relaxed ${wifiMessage.kind === "error" ? "text-danger" : "text-success"}`}>
                {wifiMessage.text}
              </p>
            ) : (
              <p className="text-[12px] text-foreground/45">
                {t("home.wireless.hint")}
              </p>
            )}
          </div>

          {/* Fastboot A/B slot switch */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <ArrowLeftRight size={15} className="text-accent" /> {t("home.slot.title")}
            </p>
            <div className="flex items-center justify-between gap-2">
              <span className="text-[12.5px] text-foreground/60">
                {isFastboot && targetSlot
                  ? t("home.slot.currentTarget", { from: currentSlot.toUpperCase(), to: targetSlot.toUpperCase() })
                  : t("home.slot.unavailableHint")}
              </span>
              <Button
                variant="secondary"
                size="md"
                className="shrink-0"
                onPress={askSwitchSlot}
                isPending={slotBusy}
                isDisabled={slotBusy || !isFastboot || !targetSlot}
              >
                <ArrowLeftRight size={14} />
                {t("home.slot.button")}
              </Button>
            </div>
            {slotMessage ? (
              <p className={`text-[12px] leading-relaxed ${slotMessage.kind === "error" ? "text-danger" : "text-success"}`}>
                {slotMessage.text}
              </p>
            ) : null}
          </div>

          {/* Multi-device inventory */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <ListChecks size={15} className="text-accent" /> {t("home.inventory.title")}
            </p>
            <div className="flex items-end gap-2">
              <Select
                value={selectedDeviceId}
                onChange={(k) => void onPickDevice(String(k ?? ""))}
                placeholder={listEntries.length === 0 ? t("home.inventory.empty") : t("home.inventory.placeholder")}
                isDisabled={listEntries.length === 0}
                fullWidth
                className="min-w-0 flex-1 text-[12.5px]"
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    {listEntries.map((e) => (
                      <ListBox.Item key={e.id} id={e.id}>
                        {e.label}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
              <Button variant="ghost" size="md" className="shrink-0" onPress={() => void loadDeviceList()}>
                {t("home.inventory.refresh")}
              </Button>
            </div>
            {listError ? (
              <p className="text-[12px] leading-relaxed text-danger">{listError}</p>
            ) : listMessage ? (
              <p className={`text-[12px] leading-relaxed ${listMessage.kind === "error" ? "text-danger" : "text-success"}`}>
                {listMessage.text}
              </p>
            ) : (
              <p className="text-[12px] text-foreground/45">
                {t("home.inventory.hint")}
              </p>
            )}
          </div>

          {/* Save snapshot + tutorial */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <Save size={15} className="text-accent" /> {t("home.save.title")}
            </p>
            <div className="flex flex-wrap gap-2">
              <Button variant="secondary" size="sm" onPress={saveInfo} isPending={saveBusy} isDisabled={saveBusy}>
                <Save size={14} />
                {t("home.save.button")}
              </Button>
              <Button variant="ghost" size="sm" onPress={openTutorial}>
                <BookOpen size={14} />
                {t("home.tutorial.button")}
              </Button>
            </div>
            {saveMessage ? (
              <p className={`text-[12px] leading-relaxed ${saveMessage.kind === "error" ? "text-danger" : "text-success"}`}>
                {saveMessage.text}
              </p>
            ) : (
              <p className="text-[12px] text-foreground/45">
                {t("home.save.hint")}
              </p>
            )}
          </div>
        </Card.Content>
      </Card>

      <Card className="mt-3">
        <Card.Header className="flex flex-row items-start justify-between gap-4">
          <div>
            <h2 className="card__title">{t("home.card.info")}</h2>
            <Card.Description>{t("home.card.infoDesc")}</Card.Description>
          </div>
          <span className="text-[12px] font-medium text-foreground/40">
            {dev.connected ? t("home.card.liveRead") : t("home.chip.disconnected")}
          </span>
        </Card.Header>
        <Card.Content>
          <dl className="grid grid-cols-1 gap-x-8 sm:grid-cols-2">
            {infoRows.map(([k, v]) => (
              <div
                key={k}
                className="flex min-w-0 items-baseline justify-between gap-4 border-b border-[var(--border)] py-2.5 last:border-b-0"
              >
                <dt className="shrink-0 text-[12px] text-foreground/45">{k}</dt>
                <dd className="min-w-0 truncate text-right text-[12.5px] font-medium text-foreground/85">
                  {v}
                </dd>
              </div>
            ))}
          </dl>
        </Card.Content>
      </Card>

      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
