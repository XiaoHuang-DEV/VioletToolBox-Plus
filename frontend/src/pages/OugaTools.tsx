import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  ProgressBar,
  TextField,
  Input,
  Label,
  RadioGroup,
} from "@heroui/react";
import { FolderOpen, FileText, FileArchive, Wrench, ShieldCheck, CloudDownload, Scissors, FileCode2, Terminal } from "lucide-react";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { userMessage } from "../lib/userMessage";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { RadioOption } from "../components/Choice";
import { useI18n } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";
import { DoneBuffer } from "../lib/awaitDone";

interface DoneEvent {
  ok?: boolean;
  error?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

interface FlashScriptRow {
  name: string;
  file: string;
  slot: string;
}

/**
 * Ouga standalone tools: FastbootD repair, ARB fuse check, automatic brick
 * recovery, scattered Super pack, OFP/OPS extraction, segmented Super merge,
 * and flash.bat generation. Destructive entries (FBD repair, brick recovery)
 * carry their own confirm word; the backend re-checks it a second time.
 */
export default function OugaTools() {
  const { t } = useI18n();
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const pendingOpRef = useRef<number | null>(null);
  const busyTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const doneBufferRef = useRef<DoneBuffer<DoneEvent>>(new DoneBuffer());

  // FBD repair (OUGA-05)
  const [fbdDir, setFbdDir] = useState("");
  const [fbdProduct, setFbdProduct] = useState("");

  // ARB check (OUGA-06)
  const [arbMode, setArbMode] = useState<"device" | "image">("device");
  const [arbImage, setArbImage] = useState("");
  const [arbLines, setArbLines] = useState<string[]>([]);

  // Auto brick (OUGA-12)
  const [brickBrand, setBrickBrand] = useState("");
  const [brickSeries, setBrickSeries] = useState("");
  const [brickDevice, setBrickDevice] = useState("");

  // Standalone super pack (OUGA-15/21)
  const [packDir, setPackDir] = useState("");
  const [packDef, setPackDef] = useState("");

  // OFP / OPS extract (OUGA-16/17/23/24)
  const [ofpFile, setOfpFile] = useState("");
  const [opsFile, setOpsFile] = useState("");
  const [extractOut, setExtractOut] = useState("");

  // Segmented super merge (OUGA-18)
  const [segDir, setSegDir] = useState("");
  const [segOut, setSegOut] = useState("");

  // flash.bat (OUGA-19)
  const [batOut, setBatOut] = useState("");
  const [batSlot, setBatSlot] = useState("");
  const [batRows, setBatRows] = useState<FlashScriptRow[]>([{ name: "", file: "", slot: "" }]);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  const clearBusyFallback = useCallback(() => {
    if (busyTimerRef.current) {
      clearTimeout(busyTimerRef.current);
      busyTimerRef.current = null;
    }
  }, []);

  const armBusyFallback = useCallback(() => {
    clearBusyFallback();
    // Long ceiling mirrors the bridge long budget; explicit done event governs normally.
    busyTimerRef.current = setTimeout(() => {
      pendingOpRef.current = null;
      setBusy(false);
      pushLog("warn", t("ougaTools.warn.longIdle"));
    }, 2 * 60 * 60_000);
  }, [clearBusyFallback, pushLog, t]);

  const finishOugaTask = useCallback((d: DoneEvent) => {
    pendingOpRef.current = null;
    clearBusyFallback();
    setBusy(false);
    if (d.ok) pushLog("success", t("ougaTools.log.done"));
    else pushLog("error", userMessage(d.error) || t("ougaTools.error.failed"));
  }, [clearBusyFallback, pushLog, t]);

  const acceptOugaTask = useCallback((operationId: number, infoKey: "ougaTools.info.fbdSubmitted" | "ougaTools.info.brickSubmitted") => {
    pendingOpRef.current = operationId;
    const buffered = doneBufferRef.current.take({ operationId });
    doneBufferRef.current.clear();
    if (buffered) {
      finishOugaTask(buffered);
      return;
    }
    armBusyFallback();
    pushLog("info", t(infoKey));
  }, [armBusyFallback, finishOugaTask, pushLog, t]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (!e?.channel || e.channel === "ouga" || e.channel === "tools" || e.channel === "fastboot") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
      }
      if (ev.method === "ouga.done") {
        const d = ev.args as DoneEvent | null | undefined;
        if (typeof d?.operationId !== "number") return;
        if (pendingOpRef.current === d.operationId) {
          finishOugaTask(d);
        } else {
          doneBufferRef.current.store({ ...d, operation: d.operation ?? "ouga" });
        }
      }
    });
  }, [pushLog, finishOugaTask]);

  useEffect(() => clearBusyFallback, [clearBusyFallback]);

  const pickFolder = async (title: string, setter: (p: string) => void) => {
    const r = await api.folderPick(title);
    if (r?.path) setter(r.path);
  };

  const pickFile = async (title: string, filter: string, setter: (p: string) => void) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  // ── OUGA-05: independent FastbootD repair ──
  const startFixFastbootD = () => {
    if (!fbdDir.trim()) {
      pushLog("warn", t("ougaTools.warn.pickFbdDir"));
      return;
    }
    const product = fbdProduct.trim();
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(product)) {
      pushLog("warn", t("ougaTools.warn.fbdProduct"));
      return;
    }
    setConfirmState({
      title: t("ougaTools.dialog.fbdTitle"),
      description: t("ougaTools.dialog.fbdDesc"),
      confirmText: "OUGA-FBD-FIX",
      confirmLabel: t("ougaTools.dialog.fbdConfirm"),
      action: () =>
        (async () => {
          setBusy(true);
          setProgress(0);
          try {
            const r = await api.ougaFixFastbootD({ dir: fbdDir.trim(), expectedProduct: product, confirm: "OUGA-FBD-FIX" });
            if (!r?.ok) {
              pushLog("error", userMessage(r?.error) || t("ougaTools.error.fbdStartFailed"));
              setBusy(false);
              return;
            }
            if (typeof r.operationId === "number") {
              acceptOugaTask(r.operationId, "ougaTools.info.fbdSubmitted");
            } else {
              setBusy(false);
            }
          } catch (e) {
            pushLog("error", t("ougaTools.error.fbdFailed", { error: userMessage((e as Error).message) }));
            setBusy(false);
          }
        })(),
    });
  };

  // ── OUGA-06: read-only ARB fuse check ──
  const runArbCheck = async () => {
    setBusy(true);
    setArbLines([]);
    try {
      const r = await api.ougaArbCheck({ mode: arbMode, image: arbMode === "image" ? arbImage : undefined });
      if (!r.ok) {
        pushLog("error", userMessage(r.reason) || t("ougaTools.error.arbFailed"));
      } else {
        setArbLines(r.lines);
        r.lines.forEach((line) => pushLog(r.risk ? "warn" : "success", line));
      }
    } catch (e) {
      pushLog("error", t("ougaTools.error.arbFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-12: automatic brick recovery ──
  const startAutoBrick = () => {
    if (!brickBrand.trim() || !brickSeries.trim() || !brickDevice.trim()) {
      pushLog("warn", t("ougaTools.warn.pickBrickParams"));
      return;
    }
    setConfirmState({
      title: t("ougaTools.dialog.brickTitle"),
      description: t("ougaTools.dialog.brickDesc", {
        brand: brickBrand.trim(),
        series: brickSeries.trim(),
        device: brickDevice.trim(),
      }),
      confirmText: "OUGA-BRICK",
      confirmLabel: t("ougaTools.dialog.brickConfirm"),
      action: () =>
        (async () => {
          setBusy(true);
          setProgress(0);
          try {
            const r = await api.ougaAutoBrick({
              brand: brickBrand.trim(),
              series: brickSeries.trim(),
              device: brickDevice.trim(),
              confirm: "OUGA-BRICK",
            });
            if (!r?.ok) {
              pushLog("error", userMessage(r?.error) || t("ougaTools.error.brickStartFailed"));
              setBusy(false);
              return;
            }
            if (typeof r.operationId === "number") {
              acceptOugaTask(r.operationId, "ougaTools.info.brickSubmitted");
            } else {
              setBusy(false);
            }
          } catch (e) {
            pushLog("error", t("ougaTools.error.brickFailed", { error: userMessage((e as Error).message) }));
            setBusy(false);
          }
        })(),
    });
  };

  // ── OUGA-15/21: standalone scattered Super pack ──
  const runSuperPack = async () => {
    if (!packDir.trim()) {
      pushLog("warn", t("ougaTools.warn.pickPackDir"));
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsSuperMerge({
        imagesDir: packDir.trim(),
        superDef: packDef.trim() || undefined,
      });
      if (!r.ok) pushLog("error", userMessage(r.error) || t("ougaTools.error.superMergeFailed"));
      else pushLog("success", t("ougaTools.log.superDone", { count: r.partitions }));
    } catch (e) {
      pushLog("error", t("ougaTools.error.superMergeFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-16/23: OFP extract ──
  const runOfpExtract = async () => {
    if (!ofpFile.trim()) {
      pushLog("warn", t("ougaTools.warn.pickOfp"));
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsOfpExtract({ file: ofpFile.trim(), outputDir: extractOut.trim() || undefined });
      if (!r.ok) pushLog("error", userMessage(r.error) || t("ougaTools.error.ofpFailed"));
      else
        pushLog(
          "success",
          t("ougaTools.log.ofpDone", {
            count: r.count,
            tier: r.keyTier ?? t("ougaTools.unknown"),
          })
        );
    } catch (e) {
      pushLog("error", t("ougaTools.error.ofpFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-17/24: OPS extract ──
  const runOpsExtract = async () => {
    if (!opsFile.trim()) {
      pushLog("warn", t("ougaTools.warn.pickOps"));
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsOpsExtract({ file: opsFile.trim(), outputDir: extractOut.trim() || undefined });
      if (!r.ok) pushLog("error", userMessage(r.error) || t("ougaTools.error.opsFailed"));
      else pushLog("success", t("ougaTools.log.opsDone", { count: r.count, mbox: r.mbox }));
    } catch (e) {
      pushLog("error", t("ougaTools.error.opsFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-18: segmented Super merge ──
  const runSegMerge = async () => {
    if (!segOut.trim()) {
      pushLog("warn", t("ougaTools.warn.pickSegOut"));
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsOfpSuperMerge({ directory: segDir.trim() || undefined, output: segOut.trim() });
      if (!r.ok) pushLog("error", userMessage(r.error) || t("ougaTools.error.segFailed"));
      else
        pushLog(
          "success",
          t("ougaTools.log.segDone", {
            count: r.segmentCount,
            format: r.sourceIsSparse ? "Sparse" : "Raw",
          })
        );
    } catch (e) {
      pushLog("error", t("ougaTools.error.segFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-19: flash.bat generator ──
  const runFlashScript = async () => {
    const rows = batRows.filter((r) => r.name.trim() && r.file.trim());
    if (rows.length === 0) {
      pushLog("warn", t("ougaTools.warn.pickRow"));
      return;
    }
    if (!batOut.trim()) {
      pushLog("warn", t("ougaTools.warn.pickBatOut"));
      return;
    }
    setBusy(true);
    try {
      const r = await api.toolsFlashScript({
        outputDir: batOut.trim(),
        setActiveSlot: batSlot.trim() || undefined,
        partitions: rows.map((r) => ({ name: r.name.trim(), file: r.file.trim(), slot: r.slot.trim() || undefined })),
      });
      if (!r.ok) pushLog("error", userMessage(r.error) || t("ougaTools.error.scriptFailed"));
      else pushLog("success", t("ougaTools.log.scriptDone", { count: r.partitions }));
    } catch (e) {
      pushLog("error", t("ougaTools.error.scriptFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  const setRow = (index: number, patch: Partial<FlashScriptRow>) =>
    setBatRows((rows) => rows.map((r, i) => (i === index ? { ...r, ...patch } : r)));

  return (
    <div className="mx-auto flex min-h-full max-w-[1400px] flex-col px-6 py-6">
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("ougaTools.title")}</h1>
          <p className="page-subtitle">{t("ougaTools.subtitle")}</p>
        </div>
        <Chip color={busy ? "warning" : "default"} variant="soft" size="md">
          {busy ? t("ougaTools.chip.busy") : t("ougaTools.chip.idle")}
        </Chip>
      </div>

      <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-2">
        {/* OUGA-05 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><Wrench size={16} className="text-accent" /> {t("ougaTools.card.fbdTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>{t("ougaTools.label.fbdDir")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={fbdDir} onChange={setFbdDir} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder={t("ougaTools.placeholder.fbdDir")} />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder(t("ougaTools.pick.fbdDir"), setFbdDir)}>
                  <FolderOpen size={14} />
                </Button>
              </div>
              <p className="mt-1 text-[12px] text-foreground/50">{t("ougaTools.hint.fbdDir")}</p>
            </div>
            <div>
              <Label>{t("ougaTools.label.fbdProduct")}</Label>
              <TextField value={fbdProduct} onChange={setFbdProduct} className="mt-1.5">
                <Input placeholder={t("ougaTools.placeholder.fbdProduct")} />
              </TextField>
              <p className="mt-1 text-[12px] text-foreground/50">{t("ougaTools.hint.fbdProduct")}</p>
            </div>
            <Button variant="primary" className="mt-auto" onPress={startFixFastbootD} isPending={busy} isDisabled={busy}>{t("ougaTools.button.fbdFix")}</Button>
          </Card.Content>
        </Card>

        {/* OUGA-06 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><ShieldCheck size={16} className="text-accent" /> {t("ougaTools.card.arbTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <RadioGroup value={arbMode} onChange={(v) => setArbMode(v as "device" | "image")} orientation="horizontal" className="gap-3">
              <RadioOption value="device">{t("ougaTools.arb.device")}</RadioOption>
              <RadioOption value="image">{t("ougaTools.arb.image")}</RadioOption>
            </RadioGroup>
            {arbMode === "image" && (
              <div>
                <Label>{t("ougaTools.label.arbImage")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={arbImage} onChange={setArbImage} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder={t("ougaTools.placeholder.arbImage")} />
                  </TextField>
                  <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile(t("ougaTools.pick.arbImage"), t("ougaTools.filter.arbImage"), setArbImage)}>
                    <FolderOpen size={14} />
                  </Button>
                </div>
              </div>
            )}
            <Button variant="secondary" onPress={() => void runArbCheck()} isPending={busy} isDisabled={busy}>{t("ougaTools.button.arbCheck")}</Button>
            {arbLines.length > 0 && (
              <div className="rounded-lg border border-foreground/10 p-3 text-[12.5px] leading-relaxed">
                {arbLines.map((line, i) => <p key={i}>{line}</p>)}
              </div>
            )}
            <div className="mt-auto flex flex-col gap-2">
              <div className="flex flex-wrap gap-1.5">
                <Chip size="sm" variant="soft" color="default">{t("ougaTools.chip.arbDevice")}</Chip>
                <Chip size="sm" variant="soft" color="default">{t("ougaTools.chip.arbFirmware")}</Chip>
                <Chip size="sm" variant="soft" color="default">{t("ougaTools.chip.arbRisk")}</Chip>
              </div>
              <div className="rounded-xl border border-foreground/10 bg-foreground/[0.02] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/50">
                {t("ougaTools.hint.arb")}
              </div>
            </div>
          </Card.Content>
        </Card>

        {/* OUGA-12 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><CloudDownload size={16} className="text-accent" /> {t("ougaTools.card.brickTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div className="grid grid-cols-3 gap-2">
              <div>
                <Label>brand</Label>
                <Input value={brickBrand} onChange={(e) => setBrickBrand(e.target.value)} placeholder={t("ougaTools.placeholder.brand")} />
              </div>
              <div>
                <Label>series</Label>
                <Input value={brickSeries} onChange={(e) => setBrickSeries(e.target.value)} placeholder={t("ougaTools.placeholder.series")} />
              </div>
              <div>
                <Label>device</Label>
                <Input value={brickDevice} onChange={(e) => setBrickDevice(e.target.value)} placeholder={t("ougaTools.placeholder.device")} />
              </div>
            </div>
            <p className="text-[12px] text-foreground/50">{t("ougaTools.hint.brick")}</p>
            <Button variant="danger" className="mt-auto" onPress={startAutoBrick} isPending={busy} isDisabled={busy}>{t("ougaTools.button.brick")}</Button>
          </Card.Content>
        </Card>

        {/* OUGA-15/21 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><Scissors size={16} className="text-accent" /> {t("ougaTools.card.superTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>{t("ougaTools.label.packDir")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={packDir} onChange={setPackDir} isReadOnly className="min-w-0 flex-1"><Input placeholder={t("ougaTools.placeholder.packDir")} /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder(t("ougaTools.pick.packDir"), setPackDir)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>{t("ougaTools.label.packDef")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={packDef} onChange={setPackDef} isReadOnly className="min-w-0 flex-1"><Input placeholder={t("ougaTools.placeholder.packDef")} /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile(t("ougaTools.pick.packDef"), t("ougaTools.filter.packDef"), setPackDef)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <Button variant="secondary" className="mt-auto" onPress={() => void runSuperPack()} isPending={busy} isDisabled={busy}>{t("ougaTools.button.mergeSuper")}</Button>
          </Card.Content>
        </Card>

        {/* OUGA-16/23 + 17/24 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><FileArchive size={16} className="text-accent" /> {t("ougaTools.card.extractTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>{t("ougaTools.label.ofp")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={ofpFile} onChange={setOfpFile} isReadOnly className="min-w-0 flex-1"><Input placeholder={t("ougaTools.placeholder.ofp")} /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile(t("ougaTools.pick.ofp"), t("ougaTools.filter.ofp"), setOfpFile)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>{t("ougaTools.label.ops")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={opsFile} onChange={setOpsFile} isReadOnly className="min-w-0 flex-1"><Input placeholder={t("ougaTools.placeholder.ops")} /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile(t("ougaTools.pick.ops"), t("ougaTools.filter.ops"), setOpsFile)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>{t("ougaTools.label.extractOut")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={extractOut} onChange={setExtractOut} isReadOnly className="min-w-0 flex-1"><Input placeholder={t("ougaTools.placeholder.extractOut")} /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder(t("ougaTools.pick.extractOut"), setExtractOut)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div className="mt-auto flex gap-2">
              <Button variant="secondary" onPress={() => void runOfpExtract()} isPending={busy} isDisabled={busy} className="flex-1">{t("ougaTools.button.ofpExtract")}</Button>
              <Button variant="secondary" onPress={() => void runOpsExtract()} isPending={busy} isDisabled={busy} className="flex-1">{t("ougaTools.button.opsExtract")}</Button>
            </div>
          </Card.Content>
        </Card>

        {/* OUGA-18 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><Scissors size={16} className="text-accent" /> {t("ougaTools.card.segTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>{t("ougaTools.label.segDir")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={segDir} onChange={setSegDir} isReadOnly className="min-w-0 flex-1"><Input placeholder={t("ougaTools.placeholder.segDir")} /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder(t("ougaTools.pick.segDir"), setSegDir)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>{t("ougaTools.label.segOut")}</Label>
              <TextField value={segOut} onChange={setSegOut} className="mt-1.5 w-full"><Input placeholder={t("ougaTools.placeholder.segOut")} /></TextField>
            </div>
            <Button variant="secondary" className="mt-auto" onPress={() => void runSegMerge()} isPending={busy} isDisabled={busy}>{t("ougaTools.button.segMerge")}</Button>
          </Card.Content>
        </Card>

        {/* OUGA-19 */}
        <Card className="col-span-1 min-[1120px]:col-span-2">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><FileCode2 size={16} className="text-accent" /> {t("ougaTools.card.batTitle")}</h2></Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="grid grid-cols-1 gap-2 text-[12px] text-foreground/60 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)_minmax(0,1fr)_auto]">
              <span>{t("ougaTools.col.name")}</span><span>{t("ougaTools.col.file")}</span><span>{t("ougaTools.col.slot")}</span><span className="hidden sm:block"></span>
            </div>
            {batRows.map((row, i) => (
              <div key={i} className="grid grid-cols-1 gap-2 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)_minmax(0,1fr)_auto]">
                <TextField value={row.name} onChange={(v) => setRow(i, { name: v })}><Input placeholder="boot" /></TextField>
                <TextField value={row.file} onChange={(v) => setRow(i, { file: v })}><Input placeholder={t("ougaTools.placeholder.imageAbs")} /></TextField>
                <TextField value={row.slot} onChange={(v) => setRow(i, { slot: v })}><Input placeholder="a / b" /></TextField>
                <Button variant="ghost" size="sm" isIconOnly onPress={() => setBatRows((rows) => rows.filter((_, idx) => idx !== i))} aria-label={t("ougaTools.aria.deleteRow")}>✕</Button>
              </div>
            ))}
            <div className="flex flex-wrap items-end gap-2">
              <div className="flex flex-col gap-1">
                <span aria-hidden="true" className="h-5" />
                <Button variant="secondary" size="md" onPress={() => setBatRows((rows) => [...rows, { name: "", file: "", slot: "" }])}>{t("ougaTools.button.addRow")}</Button>
              </div>
              <div className="w-40">
                <Label>{t("ougaTools.label.activeSlot")}</Label>
                <Input value={batSlot} onChange={(e) => setBatSlot(e.target.value)} placeholder="a / b" />
              </div>
              <div className="min-w-0 flex-1">
                <Label>{t("ougaTools.label.batOut")}</Label>
                <Input className="w-full" value={batOut} onChange={(e) => setBatOut(e.target.value)} readOnly placeholder={t("ougaTools.placeholder.batOut")} />
              </div>
              <div className="flex flex-col gap-1">
                <span aria-hidden="true" className="h-5" />
                <Button variant="secondary" size="md" isIconOnly aria-label={t("ougaTools.aria.pickBatOut")} onPress={() => void pickFolder(t("ougaTools.pick.batOut"), setBatOut)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <Button variant="secondary" onPress={() => void runFlashScript()} isPending={busy} isDisabled={busy}>{t("ougaTools.button.genBat")}</Button>
          </Card.Content>
        </Card>
      </div>

      <div className="mt-3 flex shrink-0 flex-col rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">{t("ougaTools.log.title")}</span>
          <div className="flex-1 px-2"><ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" /></div>
          <Button variant="ghost" size="sm" isIconOnly onPress={() => clearLogs()} aria-label={t("ougaTools.log.clearAria")}><Terminal size={14} /></Button>
        </div>
        <div ref={logRef} className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed">
          {logs.length === 0 ? <p className="text-foreground/40">{t("ougaTools.log.empty")}</p> : logs.map((l, i) => (
            <p key={i} className={l.level === "success" ? "text-success" : l.level === "warn" ? "text-warning" : l.level === "error" ? "text-danger" : "text-foreground/70"}>{l.text}</p>
          ))}
        </div>
      </div>
      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
