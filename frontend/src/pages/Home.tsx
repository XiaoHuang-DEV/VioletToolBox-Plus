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

const REBOOT_MODES = [
  { mode: "system", label: "系统", icon: Power, variant: "primary" as const },
  { mode: "fastboot", label: "Fastboot", icon: Terminal, variant: "secondary" as const },
  { mode: "fastbootd", label: "FastbootD", icon: Cable, variant: "secondary" as const },
  { mode: "recovery", label: "Recovery", icon: Shield, variant: "secondary" as const },
];

// Extra reboot-style actions dispatched through the backend whitelist. The two
// destructive entries carry the confirm word the backend RequireConfirm gate
// expects; sideload needs no confirmation.
const EXTRA_REBOOTS = [
  { key: "sideload", label: "重启到 Sideload 模式", confirm: undefined },
  { key: "oem-edl", label: "进入 EDL（OEM EDL）", confirm: "OEM-EDL" },
  { key: "poweroff", label: "关机", confirm: "POWEROFF" },
];

// Controlled misc exception (EDL-13/14): the backend writes a fixed 2048-byte
// bootloader_message image to misc, preceded by a dd backup and followed by a
// byte-level read-back; any mismatch rolls the original block back. Only ADB +
// root can reach it, so these entries stay separate from the plain reboot list.
const MISC_REBOOTS = [
  { key: "recovery", label: "强制重启到 Recovery（misc 补丁）" },
  { key: "fastbootd", label: "强制重启到 FastbootD（misc 补丁）" },
] as const;

const TUTORIAL_URL = "https://violettool.top/";

type ToolMessage = { kind: "error" | "success"; text: string };

export default function Home() {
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
      setRefreshError("设备状态读取失败，请确认 USB 调试已授权后重试。");
    } finally {
      setLoading(false);
    }
  }, []);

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
      setListError(`设备列表读取失败：${(e as Error).message}`);
    }
  }, []);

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
      setRebootError(`重启失败：${(e as Error).message}`);
    }
  };

  const runExtraReboot = async (key: string, confirm?: string) => {
    setRebootError(null);
    try {
      await api.deviceExtraReboot(key, confirm);
    } catch (e) {
      setRebootError(`指令执行失败：${(e as Error).message}`);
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
        setMiscMessage({ kind: "success", text: "misc 已写入并校验通过，设备正在重启" });
      } else {
        setMiscMessage({ kind: "error", text: r?.message || r?.reason || "misc 写入失败" });
      }
    } catch (e) {
      setMiscMessage({ kind: "error", text: `misc 写入失败：${(e as Error).message}` });
    } finally {
      setMiscBusy(false);
    }
  };

  const onMiscRebootChange = (key: string) => {
    const entry = MISC_REBOOTS.find((e) => e.key === key);
    if (!entry) return;
    const target = entry.key === "recovery" ? "Recovery" : "FastbootD";
    setConfirmState({
      title: `强制重启到 ${target}（misc 补丁）`,
      description:
        `将向 misc 分区写入内置的 ${entry.key === "recovery" ? "boot-recovery" : "boot-fastboot"} 镜像后重启进入 ${target}。\n\n` +
        `写前会自动 dd 备份原 misc 并校验大小，写后回读 2048 字节逐字节比对，任一环节失败自动回滚；` +
        `仅 ADB 连接且已获取 root 时可用。\n\n请输入确认词「MISC-REBOOT」以继续。`,
      confirmText: "MISC-REBOOT",
      confirmLabel: "确认执行",
      action: () => void runMiscReboot(entry.key),
    });
  };

  const onExtraRebootChange = (key: string) => {
    if (!key) return;
    const entry = EXTRA_REBOOTS.find((e) => e.key === key);
    if (!entry) return;
    if (entry.confirm) {
      setConfirmState({
        title: entry.key === "oem-edl" ? "进入 EDL（OEM EDL）" : "关机",
        description:
          entry.key === "oem-edl"
            ? `将通过 Fastboot 发送 \`oem edl\` 进入 9008 下载模式，设备重启后当前连接会中断。\n\n请输入确认词「${entry.confirm}」以继续。`
            : `将通过 ADB 执行关机（reboot -p），设备立即断电，当前连接会中断。\n\n请输入确认词「${entry.confirm}」以继续。`,
        confirmText: entry.confirm,
        confirmLabel: "确认执行",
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
      setWifiMessage({ kind: "error", text: "请输入设备 IP 地址和端口，例如 192.168.1.10:5555" });
      return;
    }
    setWifiBusy(true);
    setWifiMessage(null);
    try {
      const r = await api.deviceWirelessConnect(endpoint);
      setWifiMessage({ kind: "success", text: `已连接到 ${r.endpoint}` });
    } catch (e) {
      setWifiMessage({ kind: "error", text: `无线调试失败：${(e as Error).message}` });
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
        text: `槽位已从 ${r.previous.toUpperCase()} 切换到 ${r.target.toUpperCase()}`,
      });
      await refresh();
    } catch (e) {
      setSlotMessage({ kind: "error", text: `切换槽位失败：${(e as Error).message}` });
    } finally {
      setSlotBusy(false);
    }
  };

  const askSwitchSlot = () => {
    if (!targetSlot) {
      setSlotMessage({ kind: "error", text: "当前槽位不是 a/b，无法计算对侧槽位，请先在 Fastboot 模式刷新。" });
      return;
    }
    setConfirmState({
      title: "切换启动槽位",
      description:
        `当前槽位 ${currentSlot.toUpperCase()}，将切换到 ${targetSlot.toUpperCase()}。\n\n` +
        `切换后下次启动使用新槽位，请输入确认词「SWITCH-SLOT」以继续。`,
      confirmText: "SWITCH-SLOT",
      confirmLabel: "切换槽位",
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
    try {
      await navigator.clipboard.writeText(entry.serial);
      setListMessage({ kind: "success", text: `已复制序列号 ${entry.serial}` });
    } catch {
      setListMessage({ kind: "success", text: `已选中 ${entry.label}` });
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
        setSaveMessage({ kind: "success", text: `设备信息已保存到 ${r.path}` });
      } else {
        setSaveMessage({ kind: "error", text: "设备信息保存失败：未返回保存路径" });
      }
    } catch (e) {
      setSaveMessage({ kind: "error", text: `保存设备信息失败：${(e as Error).message}` });
    } finally {
      setSaveBusy(false);
    }
  };

  const openTutorial = async () => {
    try {
      await api.shellOpenExternal(TUTORIAL_URL);
    } catch (e) {
      setSaveMessage({ kind: "error", text: `打开教程链接失败：${(e as Error).message}` });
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
    ["设备序列号", dev.serial || "—"],
    ["设备名称", dev.deviceName || "—"],
    ["设备代号", dev.deviceCode || "—"],
    ["安卓版本", dev.androidVersion || "—"],
    ["解锁状态", dev.unlockStatus || "—"],
    ["版本信息", dev.versionInfo || "—"],
    ["内核版本", dev.kernelVersion || "—"],
    ["构建日期", dev.buildDate || "—"],
    ["A/B分区", dev.abPartition || "—"],
    ["CPU厂家", dev.cpuVendor || "—"],
    ["CPU代号", dev.cpuCode || "—"],
    ["CPU名称", dev.cpuName || "—"],
    ["操作系统", dev.os || "—"],
    ["SELinux", dev.selinux || "—"],
  ];

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      <header className="mb-4 flex items-start justify-between gap-6">
        <div className="min-w-0">
          <h1 className="page-title">主页</h1>
          <p className="page-subtitle">设备状态、空间占用与快捷操作</p>
        </div>
        <div className="flex shrink-0 items-center gap-2.5">
          <Chip color={statusColor} variant="soft" size="md">
            {dev.connected ? dev.connectionType : "未连接"}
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
            {loading ? "读取中" : "刷新设备"}
            <span aria-live="polite" className="sr-only">
              {loading ? "正在刷新设备状态" : ""}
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
              <h2 className="card__title">设备状态</h2>
              <Card.Description>连接设备后自动读取硬件与系统信息</Card.Description>
            </div>
            <span className="flex items-center gap-1.5 text-[12px] font-medium text-foreground/45">
              <span
                className={`h-1.5 w-1.5 rounded-full ${
                  dev.connected ? "bg-success" : "bg-foreground/25"
                }`}
              />
              {dev.connected ? "在线" : "离线"}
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
                      {dev.deviceName || "已连接设备"}
                    </span>
                  </div>
                  <p className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-1 text-[12px] text-foreground/50">
                    <span>
                      序列号{" "}
                      <span className="mono-data text-foreground/70">{dev.serial || "—"}</span>
                    </span>
                    <span className="h-3 w-px bg-foreground/15" />
                    <span>安卓 {dev.androidVersion || "未知"}</span>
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
                      等待设备连接
                    </p>
                    <p className="mt-0.5 text-[12px] text-muted">
                      连接 USB 并开启调试授权后，刷新即可读取。
                    </p>
                  </div>
                </div>
                <div className="grid gap-3 border-t border-[var(--border)] pt-3 text-[12px] text-muted sm:grid-cols-3">
                  {[
                    ["连接设备", "USB 数据线连接电脑"],
                    ["开启调试", "允许此电脑的调试授权"],
                    ["刷新状态", "点击右上角「刷新设备」"],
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
                  <BatteryMedium size={13} /> 电池温度
                </p>
                <div className="mt-2 flex items-baseline gap-1">
                  <span className="metric-value">{dev.connected ? dev.batteryTemp : "—"}</span>
                  {dev.connected ? (
                    <span className="text-[12px] text-foreground/45">℃</span>
                  ) : null}
                </div>
                <p className="mt-1 text-[12px] text-foreground/40">
                  {dev.connected ? "实时温度" : "连接后读取"}
                </p>
              </div>

              <div className="flex flex-col justify-center sm:px-4">
                <p className="metric-label flex items-center gap-1.5">
                  <HardDrive size={13} /> 内部存储
                </p>
                <div className="mt-2">
                  <span className="metric-value">
                    {storageMissing ? "—" : `${storagePercent.toFixed(1)}%`}
                  </span>
                </div>
                {storageMissing ? (
                  <p className="mt-1 text-[12px] text-foreground/40">连接后读取</p>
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
                  <MemoryStick size={13} /> 运行内存
                </p>
                <div className="mt-2">
                  <span className="metric-value">
                    {memoryMissing ? "—" : `${memoryPercent.toFixed(1)}%`}
                  </span>
                </div>
                {memoryMissing ? (
                  <p className="mt-1 text-[12px] text-foreground/40">连接后读取</p>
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
                  <Shield size={13} /> 系统安全
                </p>
                <div className="mt-2 min-w-0">
                  <span className="block truncate text-[14px] font-semibold" title={dev.selinux || ""}>
                    {dev.connected ? dev.selinux || "未知" : "—"}
                  </span>
                </div>
                <p className="mt-1 text-[12px] text-foreground/40">
                  {dev.connected ? "SELinux 状态" : "连接后读取"}
                </p>
              </div>
            </div>
          </Card.Content>
        </Card>

        <Card className="flex flex-col">
          <Card.Header className="flex flex-row items-start justify-between gap-4">
            <div>
              <h2 className="card__title">快捷操作</h2>
              <Card.Description>重启后当前连接会中断</Card.Description>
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
                    {m.label}
                  </Button>
                );
              })}
            </div>

            <div className="flex min-w-0 flex-col gap-1.5">
              <Label className="text-[12px] text-foreground/50">更多重启指令</Label>
              <Select
                value=""
                onChange={(k) => onExtraRebootChange(String(k ?? ""))}
                placeholder="选择额外重启指令"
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
                        {e.label}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
            </div>

            <div className="flex min-w-0 flex-col gap-1.5">
              <Label className="text-[12px] text-foreground/50">misc 补丁重启（仅 ADB + root）</Label>
              <Select
                value=""
                onChange={(k) => onMiscRebootChange(String(k ?? ""))}
                placeholder="选择 Recovery / FastbootD"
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
                        {e.label}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
              {miscBusy ? (
                <p className="text-[12px] leading-relaxed text-foreground/50">
                  正在备份、写入并回读校验 misc，请勿断开数据线…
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
                设备无法进入系统时，可直接切换到 9008 下载模式。
              </p>
              <Button
                variant="danger"
                size="md"
                fullWidth
                className="justify-start gap-2"
                onPress={() => reboot("edl")}
              >
                <Terminal size={14} />
                进入 9008（EDL）
              </Button>
            </div>
          </Card.Content>
        </Card>
      </div>

      {/* Connection tools: wireless debug, slot switch, device inventory, info snapshot */}
      <Card className="mt-3">
        <Card.Header className="flex flex-row items-start justify-between gap-4">
          <div>
            <h2 className="card__title">连接工具</h2>
            <Card.Description>有线转无线、槽位切换与设备信息管理</Card.Description>
          </div>
        </Card.Header>
        <Card.Content className="grid gap-3 sm:grid-cols-2">
          {/* Wired-to-wireless debug */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <Wifi size={15} className="text-accent" /> 无线调试
            </p>
            <div className="grid grid-cols-[minmax(0,1fr)_6rem_auto] items-end gap-2">
              <div className="flex min-w-0 flex-col gap-1">
                <Label>设备 IP 地址</Label>
                <TextField value={wifiIp} onChange={setWifiIp}>
                  <Input placeholder="192.168.1.10" aria-label="设备 IP 地址" />
                </TextField>
              </div>
              <div className="flex min-w-0 flex-col gap-1">
                <Label>端口</Label>
                <TextField value={wifiPort} onChange={setWifiPort}>
                  <Input placeholder="5555" aria-label="端口" />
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
                连接
              </Button>
            </div>
            {wifiMessage ? (
              <p className={`text-[12px] leading-relaxed ${wifiMessage.kind === "error" ? "text-danger" : "text-success"}`}>
                {wifiMessage.text}
              </p>
            ) : (
              <p className="text-[12px] text-foreground/45">
                先 USB 连接并授权，开启无线调试后输入设备 IP 与端口。
              </p>
            )}
          </div>

          {/* Fastboot A/B slot switch */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <ArrowLeftRight size={15} className="text-accent" /> 切换槽位
            </p>
            <div className="flex items-center justify-between gap-2">
              <span className="text-[12.5px] text-foreground/60">
                {isFastboot && targetSlot
                  ? `当前 ${currentSlot.toUpperCase()} 槽 → 目标 ${targetSlot.toUpperCase()} 槽`
                  : "仅 Fastboot 模式可用，刷新后读取 current-slot"}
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
                切换槽位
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
              <ListChecks size={15} className="text-accent" /> 已连接设备
            </p>
            <div className="flex items-end gap-2">
              <Select
                value={selectedDeviceId}
                onChange={(k) => void onPickDevice(String(k ?? ""))}
                placeholder={listEntries.length === 0 ? "暂无可选设备" : "选择设备复制序列号"}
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
                刷新列表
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
                列出 ADB 与 Fastboot 串口，选中后复制序列号。
              </p>
            )}
          </div>

          {/* Save snapshot + tutorial */}
          <div className="flex flex-col gap-2.5 rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3">
            <p className="flex items-center gap-1.5 text-[13px] font-semibold">
              <Save size={15} className="text-accent" /> 设备信息
            </p>
            <div className="flex flex-wrap gap-2">
              <Button variant="secondary" size="sm" onPress={saveInfo} isPending={saveBusy} isDisabled={saveBusy}>
                <Save size={14} />
                保存设备信息
              </Button>
              <Button variant="ghost" size="sm" onPress={openTutorial}>
                <BookOpen size={14} />
                全功能使用教程
              </Button>
            </div>
            {saveMessage ? (
              <p className={`text-[12px] leading-relaxed ${saveMessage.kind === "error" ? "text-danger" : "text-success"}`}>
                {saveMessage.text}
              </p>
            ) : (
              <p className="text-[12px] text-foreground/45">
                将当前设备快照保存为文本文件；教程在浏览器中打开。
              </p>
            )}
          </div>
        </Card.Content>
      </Card>

      <Card className="mt-3">
        <Card.Header className="flex flex-row items-start justify-between gap-4">
          <div>
            <h2 className="card__title">设备信息</h2>
            <Card.Description>序列号、系统版本与处理器信息</Card.Description>
          </div>
          <span className="text-[12px] font-medium text-foreground/40">
            {dev.connected ? "实时读取" : "未连接"}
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
