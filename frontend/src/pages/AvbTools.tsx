import { useCallback, useEffect, useRef, useState } from "react";
import { Button, Card, Chip, Input, Label, Select, ListBox, Alert } from "@heroui/react";
import { ShieldCheck, FileSearch, FileSignature, FolderOpen, AlertTriangle } from "lucide-react";
import { api, onHostEvent, type AvbAnalyzeResult } from "../lib/api";
import { userMessage } from "../lib/userMessage";
import { DoneBuffer, startDoneWatchdog, doneTimeoutMessage, type DoneWatchdog } from "../lib/awaitDone";
import { CheckboxOption } from "../components/Choice";
import ConfirmDialog from "../components/ConfirmDialog";
import { useI18n, type I18nKey } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";

interface AvbArtifact {
  partition: string;
  path: string;
  sha256: string;
  readback: string;
}

interface AvbDoneEvent {
  ok?: boolean;
  error?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
  outputDir?: string;
  artifacts?: AvbArtifact[];
  note?: string;
}

type SignMode = "nonChained" | "chained" | "aosp";

const MODE_LABEL_KEY: Record<SignMode, I18nKey> = {
  nonChained: "avb.mode.nonChained",
  chained: "avb.mode.chained",
  aosp: "avb.mode.aosp",
};

export default function AvbTools() {
  const { t } = useI18n();
  // ── analyze state (read-only) ──
  const [vbmetaPath, setVbmetaPath] = useState("");
  const [analysis, setAnalysis] = useState<AvbAnalyzeResult | null>(null);
  const [analyzing, setAnalyzing] = useState(false);

  // ── sign state (destructive; AVB-SIGN confirm) ──
  const [mode, setMode] = useState<SignMode>("nonChained");
  const [bootPath, setBootPath] = useState("");
  const [initBootPath, setInitBootPath] = useState("");
  const [vbmetaSignPath, setVbmetaSignPath] = useState("");
  const [vbmetaSystemPath, setVbmetaSystemPath] = useState("");
  const [outputDir, setOutputDir] = useState("");
  const [useOriginalSalt, setUseOriginalSalt] = useState(false);
  const [keySelection, setKeySelection] = useState(0);
  const [keyFile, setKeyFile] = useState("");
  const [signing, setSigning] = useState(false);
  const [artifacts, setArtifacts] = useState<AvbArtifact[]>([]);
  const [signOutputDir, setSignOutputDir] = useState("");
  const [confirmSpec, setConfirmSpec] = useState<{ action: () => void } | null>(null);

  const { logs, pushLog } = useLogLines(200);
  const pendingOpRef = useRef<number | null>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);
  const doneBufferRef = useRef(new DoneBuffer<AvbDoneEvent>());

  // Missing avb.done backstop: release the sign gate and warn that the backend
  // status is unknown instead of leaving the button permanently disabled.
  const onSignWatchdogTimeout = () => {
    watchdogRef.current = null;
    pendingOpRef.current = null;
    setSigning(false);
    pushLog("warn", doneTimeoutMessage());
  };

  // Clear the pending watchdog when the page unmounts.
  useEffect(() => () => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  const finishSign = useCallback((d: AvbDoneEvent) => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
    pendingOpRef.current = null;
    setSigning(false);
    if (d.ok) {
      pushLog("success", t("avb.log.signDone"));
      if (d.outputDir) setSignOutputDir(d.outputDir);
      if (d.artifacts) setArtifacts(d.artifacts);
      if (d.note) pushLog("warn", d.note);
    } else {
      pushLog("error", userMessage(d.error) || t("avb.log.signFailed"));
    }
  }, [pushLog, t]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null;
        if (!e?.channel || e.channel === "avb") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
        return;
      }
      if (ev.method !== "avb.done") return;
      const d = ev.args as AvbDoneEvent | null;
      if (typeof d?.operationId !== "number") return;
      if (pendingOpRef.current === d.operationId) {
        finishSign(d);
      } else {
        doneBufferRef.current.store({ ...d, operation: d.operation ?? "avb" });
      }
    });
  }, [pushLog, finishSign]);

  const pickFile = async (title: string, filter: string, setter: (p: string) => void) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  const pickFolder = async (title: string, setter: (p: string) => void) => {
    const r = await api.folderPick(title);
    if (r?.path) setter(r.path);
  };

  const runAnalyze = async () => {
    if (!vbmetaPath.trim()) {
      pushLog("warn", t("avb.warn.pickVbmeta"));
      return;
    }
    setAnalyzing(true);
    setAnalysis(null);
    try {
      const r = await api.avbAnalyze(vbmetaPath.trim());
      if (!r?.ok) {
        pushLog("error", userMessage((r as unknown as { error?: string })?.error) || t("avb.error.analyzeFailed"));
        return;
      }
      setAnalysis(r);
      pushLog("info", t("avb.log.algorithm", { algorithm: r.algorithm ?? t("avb.analysis.unknown"), bits: r.mainKey.keyBits }));
      pushLog("info", t("avb.log.mainKey", { hash: r.mainKey.sha256 }));
      for (const [name, key] of Object.entries(r.chainKeys)) {
        pushLog("info", t("avb.log.chainKey", { name, bits: key.keyBits, hash: key.sha256 }));
      }
      pushLog(r.schemeHint === "unknown" ? "warn" : "success", t("avb.log.scheme", { message: r.schemeMessage }));
    } catch (e) {
      pushLog("error", e instanceof Error ? userMessage(e.message) : t("avb.error.analyzeFailed"));
    } finally {
      setAnalyzing(false);
    }
  };

  const collectImages = (): Record<string, string> => {
    const images: Record<string, string> = {};
    if (bootPath.trim()) images.boot = bootPath.trim();
    if (initBootPath.trim()) images.init_boot = initBootPath.trim();
    if (vbmetaSignPath.trim()) images.vbmeta = vbmetaSignPath.trim();
    if (vbmetaSystemPath.trim()) images.vbmeta_system = vbmetaSystemPath.trim();
    return images;
  };

  const submitSign = () => {
    const images = collectImages();
    if (Object.keys(images).length === 0) {
      pushLog("warn", t("avb.warn.pickAny"));
      return;
    }
    if (mode === "nonChained" && !vbmetaSignPath.trim()) {
      pushLog("warn", t("avb.warn.nonChainedNeedVbmeta"));
      return;
    }
    if (mode === "aosp" && !vbmetaSignPath.trim()) {
      pushLog("warn", t("avb.warn.aospNeedVbmeta"));
      return;
    }

    setConfirmSpec({
      action: () => {
        setSigning(true);
        setArtifacts([]);
        setSignOutputDir("");
        api
          .avbSign({
            mode,
            images,
            outputDir: outputDir.trim() || undefined,
            useOriginalSalt,
            keySelection,
            keyFile: keyFile.trim() || undefined,
            confirm: "AVB-SIGN",
          })
          .then((r) => {
            if (!r?.ok) {
              watchdogRef.current?.clear();
              watchdogRef.current = null;
              pushLog("error", userMessage(r?.error) || t("avb.error.signNotStarted"));
              setSigning(false);
              return;
            }
            if (typeof r.operationId === "number") {
              pendingOpRef.current = r.operationId;
              watchdogRef.current?.clear();
              const buffered = doneBufferRef.current.take({ operationId: r.operationId });
              doneBufferRef.current.clear();
              if (buffered) {
                finishSign(buffered);
              } else {
                watchdogRef.current = startDoneWatchdog("default", onSignWatchdogTimeout);
                pushLog("info", t("avb.log.submitted"));
              }
            } else {
              watchdogRef.current?.clear();
              watchdogRef.current = null;
              setSigning(false);
            }
          })
          .catch((e) => {
            watchdogRef.current?.clear();
            watchdogRef.current = null;
            pushLog("error", e instanceof Error ? userMessage(e.message) : t("avb.error.signNotStarted"));
            setSigning(false);
          });
      },
    });
  };

  return (
    <div className="mx-auto max-w-[1400px] space-y-3 px-6 py-6">
      <div className="flex items-center gap-2">
        <ShieldCheck size={20} className="text-accent" />
        <h1 className="page-title">{t("avb.title")}</h1>
      </div>
      <p className="page-subtitle">{t("avb.subtitle")}</p>

      {/* ── Read-only analysis ── */}
      <Card className="p-4">
        <div className="mb-3 flex items-center gap-2">
          <FileSearch size={16} className="text-accent" />
          <h2 className="font-medium">{t("avb.card.analyze")}</h2>
        </div>
        <div className="flex flex-wrap items-end gap-3">
          <div className="min-w-[280px] flex-1">
            <Label>{t("avb.label.vbmetaPath")}</Label>
            <Input className="w-full" value={vbmetaPath} onChange={(e) => setVbmetaPath(e.target.value)} placeholder={t("avb.placeholder.vbmetaPath")} />
          </div>
          <Button variant="secondary" onPress={() => void pickFile(t("avb.pick.vbmeta"), t("avb.filter.image"), setVbmetaPath)}>
            <FolderOpen size={15} /> {t("avb.button.browse")}
          </Button>
          <Button variant="primary" onPress={runAnalyze} isPending={analyzing} isDisabled={analyzing}>
            {t("avb.button.analyze")}
          </Button>
        </div>

        {analysis && (
          <div className="mt-3 space-y-2 text-[13px]">
            <div>
              {t("avb.analysis.algorithm")}<Chip size="sm">{analysis.algorithm ?? t("avb.analysis.unknown")}</Chip>
              {typeof analysis.rollbackIndex === "number" && (
                <span className="ml-2 text-foreground/60">{t("avb.analysis.rollbackIndex", { value: analysis.rollbackIndex })}</span>
              )}
            </div>
            <div>
              {t("avb.analysis.mainKey", { bits: analysis.mainKey.keyBits, hash: analysis.mainKey.sha256 })}
            </div>
            {Object.entries(analysis.chainKeys).map(([name, key]) => (
              <div key={name}>
                {t("avb.analysis.chainKey", { name, bits: key.keyBits, hash: key.sha256 })}
              </div>
            ))}
            <Alert status={analysis.schemeHint === "unknown" ? "warning" : "success"} className="mt-2">
              {t("avb.analysis.scheme", { message: analysis.schemeMessage })}
            </Alert>
          </div>
        )}
      </Card>

      {/* ── Destructive re-sign ── */}
      <Card className="p-4">
        <div className="mb-3 flex items-center gap-2">
          <FileSignature size={16} className="text-danger" />
          <h2 className="font-medium">{t("avb.card.sign")}</h2>
        </div>

        <div className="grid gap-3 md:grid-cols-2">
          <div className="flex flex-col gap-3">
            <div>
              <Label>{t("avb.label.mode")}</Label>
              <Select
                value={mode}
                onChange={(k) => setMode(String(k ?? "nonChained") as SignMode)}
                fullWidth
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    {(Object.entries(MODE_LABEL_KEY) as [SignMode, I18nKey][]).map(([value, labelKey]) => (
                      <ListBox.Item key={value} id={value}>
                        {t(labelKey)}
                      </ListBox.Item>
                    ))}
                  </ListBox>
                </Select.Popover>
              </Select>
            </div>
            <div>
              <Label>{t("avb.label.keyBits")}</Label>
              <Select
                value={String(keySelection)}
                onChange={(k) => setKeySelection(Number(k ?? 0))}
                fullWidth
              >
                <Select.Trigger>
                  <Select.Value />
                </Select.Trigger>
                <Select.Popover>
                  <ListBox>
                    <ListBox.Item id="0">{t("avb.keyBits.auto")}</ListBox.Item>
                    <ListBox.Item id="1">RSA4096</ListBox.Item>
                    <ListBox.Item id="2">RSA2048</ListBox.Item>
                  </ListBox>
                </Select.Popover>
              </Select>
            </div>
          </div>
          <div className="flex flex-col gap-3">
            <div>
              <Label>{t("avb.label.keyFile")}</Label>
              <div className="flex items-center gap-2">
                <Input className="min-w-0 flex-1" value={keyFile} onChange={(e) => setKeyFile(e.target.value)} placeholder={t("avb.placeholder.keyFile")} />
                <Button size="sm" variant="secondary" onPress={() => void pickFile(t("avb.pick.key"), t("avb.filter.key"), setKeyFile)}>{t("avb.button.pick")}</Button>
              </div>
            </div>
            <div>
              <div className="mb-1.5 flex items-center justify-between gap-2">
                <Label className="mb-0">{t("avb.label.outputDir")}</Label>
                <CheckboxOption isSelected={useOriginalSalt} onChange={setUseOriginalSalt}>
                  {t("avb.checkbox.keepSalt")}
                </CheckboxOption>
              </div>
              <div className="flex items-center gap-2">
                <Input className="min-w-0 flex-1" value={outputDir} onChange={(e) => setOutputDir(e.target.value)} placeholder={t("avb.placeholder.outputDir")} />
                <Button size="sm" variant="secondary" onPress={() => pickFolder(t("avb.pick.outputDir"), setOutputDir)}>
                  <FolderOpen size={14} /> {t("avb.button.browse")}
                </Button>
              </div>
            </div>
          </div>
          <div className="md:col-span-2">
            <Label>{t("avb.label.images")}</Label>
            <div className="grid gap-2 md:grid-cols-2">
              <div className="flex items-center gap-2">
                <Input className="min-w-0 flex-1" aria-label={t("avb.aria.bootPath")} value={bootPath} onChange={(e) => setBootPath(e.target.value)} placeholder={t("avb.placeholder.boot")} />
                <Button size="sm" variant="secondary" aria-label={t("avb.pick.boot")} onPress={() => void pickFile(t("avb.pick.boot"), t("avb.filter.image"), setBootPath)}>{t("avb.button.pick")}</Button>
              </div>
              <div className="flex items-center gap-2">
                <Input className="min-w-0 flex-1" aria-label={t("avb.aria.initBootPath")} value={initBootPath} onChange={(e) => setInitBootPath(e.target.value)} placeholder={t("avb.placeholder.initBoot")} />
                <Button size="sm" variant="secondary" aria-label={t("avb.pick.initBoot")} onPress={() => void pickFile(t("avb.pick.initBoot"), t("avb.filter.image"), setInitBootPath)}>{t("avb.button.pick")}</Button>
              </div>
              <div className="flex items-center gap-2">
                <Input className="min-w-0 flex-1" aria-label={t("avb.aria.vbmetaPath")} value={vbmetaSignPath} onChange={(e) => setVbmetaSignPath(e.target.value)} placeholder={t("avb.placeholder.vbmetaSign")} />
                <Button size="sm" variant="secondary" aria-label={t("avb.pick.vbmetaSign")} onPress={() => void pickFile(t("avb.pick.vbmetaSign"), t("avb.filter.image"), setVbmetaSignPath)}>{t("avb.button.pick")}</Button>
              </div>
              <div className="flex items-center gap-2">
                <Input className="min-w-0 flex-1" aria-label={t("avb.aria.vbmetaSystemPath")} value={vbmetaSystemPath} onChange={(e) => setVbmetaSystemPath(e.target.value)} placeholder={t("avb.placeholder.vbmetaSystem")} />
                <Button size="sm" variant="secondary" aria-label={t("avb.pick.vbmetaSystem")} onPress={() => void pickFile(t("avb.pick.vbmetaSystem"), t("avb.filter.image"), setVbmetaSystemPath)}>{t("avb.button.pick")}</Button>
              </div>
            </div>
            <p className="mt-1.5 text-[12px] text-foreground/50">
              {t("avb.hint.images")}
            </p>
          </div>

        </div>

        <Alert status="danger" className="mt-3">
          <div className="flex gap-2">
            <AlertTriangle size={16} className="mt-0.5 shrink-0" />
            <span>
              {t("avb.alert.sign")}
            </span>
          </div>
        </Alert>

        <div className="mt-3 flex justify-end">
          <Button variant="danger" onPress={submitSign} isPending={signing} isDisabled={signing}>
            {t("avb.button.startSign")}
          </Button>
        </div>

        {signOutputDir && (
          <div className="mt-3 text-[13px]">
            {t("avb.artifacts.dir", { dir: signOutputDir })}
          </div>
        )}
        {artifacts.length > 0 && (
          <div className="mt-3 space-y-1 text-[13px]">
            {artifacts.map((a) => (
              <div key={a.partition} className="break-all">
                <Chip size="sm">{a.partition}</Chip> {a.path}
                <span className="ml-2 font-mono text-[12px] text-foreground/60">sha256 {a.sha256}</span>
              </div>
            ))}
          </div>
        )}
      </Card>

      {/* ── Log ── */}
      <Card className="p-4">
        <h2 className="mb-2 font-medium">{t("avb.card.log")}</h2>
        <div className="min-h-24 max-h-48 overflow-y-auto rounded bg-[var(--surface-secondary)] p-2 font-mono text-[12px] leading-relaxed">
          {logs.length === 0 ? (
            <span className="text-foreground/40">{t("avb.log.empty")}</span>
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
                        : "text-foreground/80"
                }
              >
                {l.text}
              </div>
            ))
          )}
        </div>
      </Card>

      {confirmSpec && (
        <ConfirmDialog
          spec={{
            title: t("avb.dialog.title"),
            description: t("avb.dialog.desc", { mode: t(MODE_LABEL_KEY[mode]) }),
            confirmText: "AVB-SIGN",
            confirmLabel: t("avb.confirmLabel.sign"),
            action: confirmSpec.action,
          }}
          onClose={() => setConfirmSpec(null)}
        />
      )}
    </div>
  );
}
