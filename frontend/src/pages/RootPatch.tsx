import { useCallback, useEffect, useRef, useState } from "react";
import {
  Alert,
  Button,
  Card,
  Chip,
  Input,
  Label,
  ListBox,
  Select,
  TextField,
} from "@heroui/react";
import { FileKey2, FolderOpen, ShieldAlert, Smartphone, Wrench } from "lucide-react";
import { api, onHostEvent } from "../lib/api";
import { userMessage } from "../lib/userMessage";
import {
  PATCH_SCHEMES,
  describePlan,
  isWritablePatchPartition,
  needsKmi,
  planBlockReason,
  type PatchPlanFacts,
} from "../lib/patchPlan";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { CheckboxOption } from "../components/Choice";
import {
  DoneBuffer,
  doneTimeoutMessage,
  startDoneWatchdogBudget,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { useI18n } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";

/** Sub-operation tags the patch channel uses to name each long task. */
type PatchTaskKind = "offline-patch" | "flash-patched" | "auto-root";

/**
 * Per-task completion budgets. Offline patching unpacks the source image and runs
 * kptools/ksud locally; auto-root additionally downloads a full ROM before it
 * reaches fastboot, so it gets the widest window of the three.
 */
const PATCH_TASK_TIMEOUT_MS: Record<PatchTaskKind, number> = {
  "offline-patch": 15 * 60_000,
  "flash-patched": 5 * 60_000,
  "auto-root": 30 * 60_000,
};

interface ActivePatchTask {
  operationId: number;
  watchdog: DoneWatchdog;
}

interface PatchDoneEvent {
  ok?: boolean;
  error?: string;
  operationId?: number;
  operation?: string;
  subOperation?: string;
  epoch?: string;
}


interface ManagerRow {
  manager: string;
  fileName: string;
  downloadUrl: string;
}

interface PlanState extends PatchPlanFacts {
  outputName: string;
  manager: string;
  sourceSize: number;
}

interface AutoRootState {
  brand: string;
  model: string;
  buildId: string;
  kernelVersion: string;
  partition: string;
  onePlus: boolean;
  kernelError: string;
}

/**
 * Offline ROOT patch: local boot/init_boot patching with the bundled kptools/ksud
 * resources, the patched-image write entry (FLASH-BOOT), and the OnePlus auto-root
 * chain (AUTOROOT). Both writes are refused by the backend unless the confirm word
 * matches, and neither is exposed through MCP.
 */
export default function RootPatch() {
  const { t } = useI18n();
  const [scheme, setScheme] = useState(PATCH_SCHEMES[0].id);
  const [kmi, setKmi] = useState("");
  const [sourceImage, setSourceImage] = useState("");
  const [managers, setManagers] = useState<ManagerRow[]>([]);
  const [plan, setPlan] = useState<PlanState | null>(null);
  const [planBusy, setPlanBusy] = useState(false);
  const [runBusy, setRunBusy] = useState(false);
  const [flashImage, setFlashImage] = useState("");
  const [flashPartition, setFlashPartition] = useState("init_boot");
  const [flashBusy, setFlashBusy] = useState(false);
  const [autoRoot, setAutoRoot] = useState<AutoRootState | null>(null);
  const [autoRootBusy, setAutoRootBusy] = useState(false);
  const [gkiBoot, setGkiBoot] = useState("");
  const [gkiKernel, setGkiKernel] = useState("");
  const [gkiOutput, setGkiOutput] = useState("");
  const [gkiPatchDtb, setGkiPatchDtb] = useState(true);
  const [gkiWantInitramfs, setGkiWantInitramfs] = useState(false);
  const [gkiBusy, setGkiBusy] = useState(false);
  const [devicesRoot, setDevicesRoot] = useState<string>("");
  const { logs, pushLog } = useLogLines(300);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const logRef = useRef<HTMLDivElement>(null);
  // One entry per long patch task currently in flight, keyed by sub-operation, so
  // each task only releases its own button and a late event from an earlier task
  // cannot clear a newer one.
  const activeTasksRef = useRef<Partial<Record<PatchTaskKind, ActivePatchTask>>>({});
  const doneBufferRef = useRef<DoneBuffer<PatchDoneEvent>>(new DoneBuffer());

  const releasePatchBusy = useCallback((kind: PatchTaskKind) => {
    if (kind === "offline-patch") setRunBusy(false);
    else if (kind === "flash-patched") setFlashBusy(false);
    else setAutoRootBusy(false);
  }, []);

  const clearPatchTask = useCallback((kind: PatchTaskKind) => {
    const task = activeTasksRef.current[kind];
    if (!task) return;
    task.watchdog.clear();
    delete activeTasksRef.current[kind];
  }, []);

  /**
   * Track a freshly submitted patch task. The ack's operation id is the only
   * identity patch.done echoes back, so without it the page cannot tell its own
   * completion from a stale one and refuses to leave the busy state.
   */
  const finishPatchTask = useCallback((kind: PatchTaskKind, d: PatchDoneEvent) => {
    clearPatchTask(kind);
    releasePatchBusy(kind);
    pushLog(d.ok ? "success" : "error", d.ok ? t("rootPatch.log.done") : userMessage(d.error) || t("rootPatch.log.failed"));
  }, [clearPatchTask, pushLog, releasePatchBusy, t]);

  const armPatchTask = useCallback(
    (kind: PatchTaskKind, ack: { operationId?: number } | null | undefined) => {
      const operationId = ack?.operationId;
      if (typeof operationId !== "number") {
        releasePatchBusy(kind);
        pushLog("error", t("rootPatch.error.noOpId"));
        return;
      }
      clearPatchTask(kind);
      const buffered = doneBufferRef.current.take({ operationId });
      doneBufferRef.current.clear();
      if (buffered) {
        finishPatchTask(kind, buffered);
        return;
      }
      const watchdog = startDoneWatchdogBudget(PATCH_TASK_TIMEOUT_MS[kind], () => {
        delete activeTasksRef.current[kind];
        releasePatchBusy(kind);
        pushLog("warn", doneTimeoutMessage());
      });
      activeTasksRef.current[kind] = { operationId, watchdog };
    },
    [clearPatchTask, finishPatchTask, pushLog, releasePatchBusy, t]
  );

  useEffect(() => {
    const tasks = activeTasksRef.current;
    return () => {
      for (const task of Object.values(tasks)) task?.watchdog.clear();
    };
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    void (async () => {
      try {
        const r = await api.patchSchemes();
        if (r?.ok) setManagers(r.schemes ?? []);
      } catch (e) {
        pushLog("error", t("rootPatch.error.schemesLoadFailed", { error: userMessage((e as Error).message) }));
      }
    })();
  }, [pushLog, t]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "patch" || e?.channel === "fastboot" || e?.channel === "adb")
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
      }
      if (ev.method === "patch.done") {
        const d = ev.args as PatchDoneEvent | null | undefined;
        const kind = d?.subOperation as PatchTaskKind | undefined;
        if (!kind) return;
        const task = activeTasksRef.current[kind];
        if (!task) {
          if (typeof d?.operationId === "number" && d.epoch) {
            doneBufferRef.current.store({ ...d, operation: d.operation ?? "patch" });
          } else {
            pushLog("warn", t("rootPatch.warn.untrackedDone"));
          }
          return;
        }
        if (d?.operationId !== task.operationId) {
          pushLog("warn", t("rootPatch.warn.mismatchedDone"));
          return;
        }
        finishPatchTask(kind, d ?? {});
      }
    });
  }, [pushLog, finishPatchTask, t]);

  const pickFile = async (title: string, filter: string, setter: (p: string) => void) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  const buildPlan = async () => {
    setPlanBusy(true);
    setPlan(null);
    try {
      const r = await api.patchPlanOffline({
        sourceImage,
        scheme,
        ...(needsKmi(scheme) ? { kmi } : {}),
      });
      if (r?.ok) {
        setPlan({
          sourceImage: r.sourceImage,
          partition: r.partition,
          resourceOk: r.resourceOk,
          missing: r.missing ?? [],
          outputName: r.outputName,
          manager: r.manager?.DisplayName ?? "",
          sourceSize: r.sourceSize,
        });
        pushLog(
          r.resourceOk ? "success" : "warn",
          r.resourceOk
            ? t("rootPatch.log.planOk", { scheme: r.scheme, partition: r.partition, output: r.outputName })
            : t("rootPatch.log.planMissing", {
                scheme: r.scheme,
                partition: r.partition,
                output: r.outputName,
                missing: (r.missing ?? []).join(t("common.listSeparator")), 
              })
        );
      } else {
        pushLog("error", userMessage(r?.error) || t("rootPatch.error.planFailed"));
      }
    } catch (e) {
      pushLog("error", t("rootPatch.error.planFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setPlanBusy(false);
    }
  };

  const runGkiBuild = async () => {
    if (!gkiBoot.trim()) {
      pushLog("warn", t("rootPatch.warn.gkiBootFirst"));
      return;
    }
    if (!gkiOutput.trim()) {
      pushLog("warn", t("rootPatch.warn.gkiOutputFirst"));
      return;
    }
    setGkiBusy(true);
    pushLog("info", t("rootPatch.log.gkiStarting"));
    try {
      const r = await api.patchGkiBuild({
        bootImage: gkiBoot.trim(),
        kernel: gkiKernel.trim() || undefined,
        outputDir: gkiOutput.trim(),
        patchDtb: gkiPatchDtb,
        wantInitramfs: gkiWantInitramfs,
      });
      if (r?.ok && r.outputPath) {
        pushLog("success", t("rootPatch.log.gkiDone", { path: r.outputPath }));
      } else {
        pushLog("error", userMessage(r?.error) || t("rootPatch.error.gkiNotStarted"));
      }
    } catch (e) {
      const message = userMessage((e as Error).message);
      pushLog(
        "error",
        message.toLowerCase().includes("magiskboot")
          ? t("rootPatch.gki.missingMagiskboot")
          : t("rootPatch.error.gkiFailed", { error: message })
      );
    } finally {
      setGkiBusy(false);
    }
  };

  const runOffline = () => {
    const block = planBlockReason(plan);
    if (block) {
      pushLog("warn", block);
      return;
    }
    setRunBusy(true);
    void (async () => {
      try {
        const r = await api.patchOfflineRun({
          sourceImage,
          scheme,
          ...(needsKmi(scheme) ? { kmi } : {}),
        });
        if (!r?.ok) {
          setRunBusy(false);
          pushLog("error", userMessage(r?.error) || t("rootPatch.error.notStarted"));
          return;
        }
        armPatchTask("offline-patch", r);
      } catch (e) {
        setRunBusy(false);
        pushLog("error", t("rootPatch.error.patchFailed", { error: userMessage((e as Error).message) }));
      }
    })();
  };

  const startFlash = () => {
    if (!flashImage.trim()) {
      pushLog("warn", t("rootPatch.warn.pickPatched"));
      return;
    }
    if (!isWritablePatchPartition(flashPartition)) {
      pushLog("warn", t("rootPatch.warn.bootOnly"));
      return;
    }
    setConfirmState({
      title: t("rootPatch.dialog.flashTitle", { partition: flashPartition }),
      description: t("rootPatch.dialog.flashDesc", { partition: flashPartition }),
      confirmText: "FLASH-BOOT",
      confirmLabel: t("rootPatch.confirmLabel.flash"),
      action: () =>
        void (async () => {
          setFlashBusy(true);
          try {
            const r = await api.patchFlashPatchedImage({
              patchedImage: flashImage,
              partition: flashPartition,
              confirm: "FLASH-BOOT",
            });
            if (!r?.ok) {
              setFlashBusy(false);
              pushLog("error", userMessage(r?.error) || t("rootPatch.error.flashNotStarted"));
              return;
            }
            armPatchTask("flash-patched", r);
          } catch (e) {
            setFlashBusy(false);
            pushLog("error", t("rootPatch.error.flashFailed", { error: userMessage((e as Error).message) }));
          }
        })(),
    });
  };

  const probeAutoRoot = async () => {
    setAutoRootBusy(true);
    setAutoRoot(null);
    try {
      const r = await api.patchAutoRootProbe();
      if (r?.ok) {
        setAutoRoot({
          brand: r.brand,
          model: r.model,
          buildId: r.buildId,
          kernelVersion: r.kernelVersion,
          partition: r.kernel?.PartitionName ?? "",
          onePlus: r.onePlus,
          kernelError: r.kernelError,
        });
        pushLog(r.onePlus ? "success" : "warn", `${r.brand} ${r.model} · ${r.kernelVersion}`);
      } else {
        pushLog("error", userMessage(r?.error) || t("rootPatch.error.identifyFailed"));
      }
    } catch (e) {
      pushLog("error", t("rootPatch.error.identifyFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setAutoRootBusy(false);
    }
  };

  const detectRootManager = async () => {
    try {
      const r = await api.rootDetectManager();
      if (!r?.ok) {
        pushLog("error", userMessage(r?.error) || t("rootPatch.error.managerProbeFailed"));
        return;
      }
      setDevicesRoot(
        r.count === 0
          ? t("rootPatch.rootManager.none")
          : r.detected.map((d) => d.label).join(" / ")
      );
      pushLog(
        "info",
        r.count === 0
          ? t("rootPatch.log.managersNone")
          : t("rootPatch.log.managersList", { list: r.detected.map((d) => d.label).join(t("common.listSeparator")) })
      );
    } catch (e) {
      pushLog("error", t("rootPatch.error.managerProbeFailedDetail", { error: userMessage((e as Error).message) }));
    }
  };

  const startAutoRoot = () => {
    if (!autoRoot?.onePlus) {
      pushLog("warn", t("rootPatch.warn.autoRootOnePlus"));
      return;
    }
    setConfirmState({
      title: t("rootPatch.dialog.autoRootTitle"),
      description: t("rootPatch.dialog.autoRootDesc"),
      confirmText: "AUTOROOT",
      confirmLabel: t("rootPatch.confirmLabel.autoRoot"),
      action: () =>
        void (async () => {
          setAutoRootBusy(true);
          try {
            const r = await api.patchAutoRootRun({ scheme, confirm: "AUTOROOT" });
            if (!r?.ok) {
              setAutoRootBusy(false);
              pushLog("error", userMessage(r?.error) || t("rootPatch.error.autoRootNotStarted"));
              return;
            }
            armPatchTask("auto-root", r);
          } catch (e) {
            setAutoRootBusy(false);
            pushLog("error", t("rootPatch.error.autoRootFailed", { error: userMessage((e as Error).message) }));
          }
        })(),
    });
  };

  const block = planBlockReason(plan);

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      <div className="mb-4">
        <h1 className="page-title">{t("rootPatch.title")}</h1>
        <p className="page-subtitle">{t("rootPatch.subtitle")}</p>
      </div>

      <div className="grid min-h-0 flex-1 grid-cols-2 gap-3">
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Wrench size={16} className="text-accent" /> {t("rootPatch.card.scheme")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div>
              <Label>{t("rootPatch.label.scheme")}</Label>
              <Select
                value={scheme}
                onChange={(k) => {
                  setScheme(String(k ?? PATCH_SCHEMES[0].id));
                  setPlan(null);
                }}
                fullWidth
                className="mt-1.5 text-[12.5px]"
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    {PATCH_SCHEMES.map((s) => (
                      <ListBox.Item key={s.id} id={s.id}>
                        {t(s.labelKey)}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
            </div>

            {needsKmi(scheme) ? (
              <div>
                <Label>{t("rootPatch.label.kmi")}</Label>
                <TextField value={kmi} onChange={setKmi} className="mt-1.5">
                  <Input placeholder={t("rootPatch.placeholder.kmi")} />
                </TextField>
                <p className="mt-1 text-[12px] text-foreground/50">
                  {t("rootPatch.hint.kmi")}
                </p>
              </div>
            ) : null}

            <div>
              <Label>{t("rootPatch.label.source")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={sourceImage} onChange={setSourceImage} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder={t("rootPatch.placeholder.source")} />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() => void pickFile(t("rootPatch.pick.source"), t("rootPatch.filter.image"), setSourceImage)}
                >
                  <FolderOpen size={14} />
                </Button>
              </div>
            </div>

            <Button
              variant="secondary"
              onPress={() => void buildPlan()}
              isPending={planBusy}
              isDisabled={planBusy || !sourceImage.trim()}
            >
              {t("rootPatch.button.genPlan")}
            </Button>

            {plan ? (
              <div className="rounded-md border border-[var(--border)] px-3 py-2 text-[12px] leading-relaxed">
                <div className="flex flex-wrap items-center gap-2">
                  <Chip size="sm" variant="soft" color={plan.resourceOk ? "success" : "warning"}>
                    {describePlan(plan)}
                  </Chip>
                  <span className="text-foreground/60">{t("rootPatch.plan.output", { name: plan.outputName })}</span>
                </div>
                <div className="mt-1 text-foreground/50">
                  {t("rootPatch.plan.meta", {
                    size: (plan.sourceSize / 1024 / 1024).toFixed(2),
                    manager: plan.manager || "—",
                  })}
                </div>
                {plan.missing.length > 0 ? (
                  <div className="mt-1 text-warning">{t("rootPatch.plan.missing", { list: plan.missing.join("; ") })}</div>
                ) : null}
              </div>
            ) : null}

            <Button
              variant="primary"
              onPress={runOffline}
              isPending={runBusy}
              isDisabled={runBusy || !!block}
            >
              {t("rootPatch.button.runOffline")}
            </Button>
            {block ? <p className="text-[12px] text-foreground/50">{block}</p> : null}

            <div className="mt-1 border-t border-[var(--border)] pt-2">
              <p className="mb-1 text-[12px] text-foreground/50">{t("rootPatch.managers.note")}</p>
              <div className="flex flex-wrap gap-2">
                {managers.map((m) => (
                  <Button
                    key={m.fileName}
                    variant="ghost"
                    size="sm"
                    onPress={() => {
                      void api.shellOpenExternal(m.downloadUrl).catch((e) =>
                        pushLog("warn", t("rootPatch.warn.openFailed", { error: userMessage((e as Error).message) }))
                      );
                    }}
                  >
                    <FileKey2 size={13} />
                    {m.manager}
                  </Button>
                ))}
              </div>
            </div>
          </Card.Content>
        </Card>

        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <ShieldAlert size={16} className="text-accent" /> {t("rootPatch.card.flash")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div>
              <Label>{t("rootPatch.label.patched")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={flashImage} onChange={setFlashImage} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder="*_patched.img" />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() => void pickFile(t("rootPatch.pick.patched"), t("rootPatch.filter.image"), setFlashImage)}
                >
                  <FolderOpen size={14} />
                </Button>
              </div>
            </div>

            <div>
              <Label>{t("rootPatch.label.partition")}</Label>
              <Select
                value={flashPartition}
                onChange={(k) => setFlashPartition(String(k ?? "init_boot"))}
                fullWidth
                className="mt-1.5 text-[12.5px]"
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    <ListBox.Item id="init_boot">init_boot</ListBox.Item>
                    <ListBox.Item id="boot">boot</ListBox.Item>
                  </ListBox>
                </Select.Popover>
              </Select>
            </div>

            <Button variant="danger" onPress={startFlash} isPending={flashBusy} isDisabled={flashBusy}>
              {t("rootPatch.button.flash")}
            </Button>

            <div className="mt-2 border-t border-[var(--border)] pt-3">
              <div className="flex items-center gap-2">
                <Smartphone size={14} className="text-foreground/50" />
                <Button variant="secondary" size="sm" onPress={() => void probeAutoRoot()} isPending={autoRootBusy}>
                  {t("rootPatch.button.identify")}
                </Button>
                <Button variant="ghost" size="sm" onPress={() => void detectRootManager()}>
                  {t("rootPatch.button.detectManager")}
                </Button>
              </div>
              {autoRoot ? (
                <div className="mt-2 text-[12px] leading-relaxed text-foreground/60">
                  <div>
                    {autoRoot.brand} {autoRoot.model} · {autoRoot.buildId || t("rootPatch.autoRoot.buildUnknown")}
                  </div>
                  <div>
                    {t("rootPatch.autoRoot.kernel", { version: autoRoot.kernelVersion || t("rootPatch.autoRoot.kernelUnknown") })}
                    {autoRoot.partition ? ` · ${t("rootPatch.autoRoot.targetPartition", { partition: autoRoot.partition })}` : ""}
                  </div>
                  {autoRoot.kernelError ? <div className="text-warning">{autoRoot.kernelError}</div> : null}
                  {!autoRoot.onePlus ? <div className="text-warning">{t("rootPatch.autoRoot.notOnePlus")}</div> : null}
                </div>
              ) : null}
              {devicesRoot ? <div className="mt-1 text-[12px] text-foreground/50">{devicesRoot}</div> : null}
              <Button
                variant="danger"
                className="mt-2"
                onPress={startAutoRoot}
                isPending={autoRootBusy}
                isDisabled={autoRootBusy || !autoRoot?.onePlus}
              >
                {t("rootPatch.button.autoRoot")}
              </Button>
            </div>

            {runBusy || flashBusy || autoRootBusy ? (
              <Alert status="accent">{t("rootPatch.alert.busy")}</Alert>
            ) : null}
          </Card.Content>
        </Card>

        <Card className="col-span-2">
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Wrench size={16} className="text-accent" /> {t("rootPatch.card.gki")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <p className="text-[12px] text-foreground/50">{t("rootPatch.gki.desc")}</p>
            <div className="grid grid-cols-1 gap-3 min-[1000px]:grid-cols-2">
              <div>
                <Label>{t("rootPatch.label.gkiBoot")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={gkiBoot} onChange={setGkiBoot} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder={t("rootPatch.placeholder.gkiBoot")} />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={() => void pickFile(t("rootPatch.pick.gkiBoot"), t("rootPatch.filter.image"), setGkiBoot)}
                  >
                    <FolderOpen size={14} />
                  </Button>
                </div>
              </div>
              <div>
                <Label>{t("rootPatch.label.gkiKernel")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={gkiKernel} onChange={setGkiKernel} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder={t("rootPatch.placeholder.gkiKernel")} />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={() => void pickFile(t("rootPatch.pick.gkiKernel"), t("rootPatch.filter.image"), setGkiKernel)}
                  >
                    <FolderOpen size={14} />
                  </Button>
                </div>
              </div>
              <div>
                <Label>{t("rootPatch.label.gkiOutput")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={gkiOutput} onChange={setGkiOutput} isReadOnly className="min-w-0 flex-1">
                    <Input />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={async () => {
                      const picked = await api.folderPick(t("rootPatch.pick.gkiOutput"));
                      if (picked?.path) setGkiOutput(picked.path);
                    }}
                  >
                    <FolderOpen size={14} />
                  </Button>
                </div>
              </div>
            </div>
            <div className="flex flex-wrap items-center gap-x-5 gap-y-2">
              <CheckboxOption
                isSelected={gkiPatchDtb}
                onChange={setGkiPatchDtb}
                className="text-[12.5px] text-foreground/70"
              >
                {t("rootPatch.gki.optionDtb")}
              </CheckboxOption>
              <CheckboxOption
                isSelected={gkiWantInitramfs}
                onChange={setGkiWantInitramfs}
                className="text-[12.5px] text-foreground/70"
              >
                {t("rootPatch.gki.optionInitramfs")}
              </CheckboxOption>
            </div>
            <div className="flex flex-wrap items-center gap-3">
              <Button
                variant="primary"
                onPress={() => void runGkiBuild()}
                isPending={gkiBusy}
                isDisabled={gkiBusy || !gkiBoot.trim() || !gkiOutput.trim()}
              >
                <Wrench size={14} />
                {t("rootPatch.button.gkiBuild")}
              </Button>
              <p className="text-[12px] text-foreground/50">{t("rootPatch.gki.hint")}</p>
            </div>
          </Card.Content>
        </Card>
      </div>

      <Card className="mt-3">
        <Card.Header>
          <h2 className="card__title text-[15px]">{t("rootPatch.card.log")}</h2>
        </Card.Header>
        <Card.Content>
          <div
            ref={logRef}
            className="min-h-24 max-h-[220px] overflow-y-auto rounded-md bg-[var(--surface-secondary)] px-3 py-2 font-mono text-[12px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <div className="text-foreground/40">{t("rootPatch.log.empty")}</div>
            ) : (
              logs.map((l, i) => (
                <div
                  key={i}
                  className={
                    l.level === "error"
                      ? "text-danger"
                      : l.level === "warn"
                        ? "text-warning"
                        : l.level === "success"
                          ? "text-success"
                          : "text-foreground/70"
                  }
                >
                  {l.text}
                </div>
              ))
            )}
          </div>
        </Card.Content>
      </Card>

      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
