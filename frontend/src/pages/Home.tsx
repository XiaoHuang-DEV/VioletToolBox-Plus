import { useCallback, useEffect, useState } from "react";
import { Button, Card, Chip, ProgressBar } from "@heroui/react";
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
} from "lucide-react";
import { api, DeviceInfo, EMPTY_DEVICE } from "../lib/api";
import { clampPercent } from "../lib/percent";

const REBOOT_MODES = [
  { mode: "system", label: "系统", icon: Power, variant: "primary" as const },
  { mode: "fastboot", label: "Fastboot", icon: Terminal, variant: "secondary" as const },
  { mode: "fastbootd", label: "FastbootD", icon: Cable, variant: "secondary" as const },
  { mode: "recovery", label: "Recovery", icon: Shield, variant: "secondary" as const },
];

export default function Home() {
  const [dev, setDev] = useState<DeviceInfo>(EMPTY_DEVICE);
  const [loading, setLoading] = useState(false);
  const [refreshError, setRefreshError] = useState<string | null>(null);
  const [rebootError, setRebootError] = useState<string | null>(null);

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

  useEffect(() => {
    // refresh is shared with the manual retry button; the effect performs the
    // initial device load, and loading/error state tracks that async request.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    refresh();
  }, [refresh]);

  const reboot = async (mode: string) => {
    setRebootError(null);
    try {
      await api.deviceReboot(mode);
    } catch (e) {
      setRebootError(`重启失败：${(e as Error).message}`);
    }
  };

  const statusColor: "default" | "success" | "warning" =
    !dev.connected ? "default" : dev.connectionType === "EDL" ? "warning" : "success";

  const storagePercent = clampPercent(Number(dev.storageUsedPercent) || 0);
  const memoryPercent = clampPercent(Number(dev.memoryUsedPercent) || 0);

  // Before the C# df value fills in, storageTotal stays "0GB": render an honest placeholder, not a fake progress bar.
  const storageMissing = !dev.storageTotal || dev.storageTotal === "0GB";
  const memoryMissing = !dev.memoryTotal || dev.memoryTotal === "0GB";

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
      <header className="mb-5 flex items-start justify-between gap-6">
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
              if (!loading) refresh();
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

      <div className="grid gap-4 min-[1180px]:grid-cols-[minmax(0,1.55fr)_minmax(320px,0.75fr)]">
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

          <Card.Content>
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

            <div className="grid grid-cols-1 gap-4 border-t border-[var(--border)] pt-4 sm:grid-cols-3 sm:gap-0 sm:divide-x sm:divide-[var(--border)]">
              <div className="sm:pr-4">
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

              <div className="sm:px-4">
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

              <div className="sm:pl-4">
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

      <Card className="mt-4">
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
    </div>
  );
}
