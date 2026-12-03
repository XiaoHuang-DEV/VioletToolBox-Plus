import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Table,
  Tabs,
  TextField,
  ToastProvider,
  ToastQueue,
  Tooltip,
} from "@heroui/react";
import type { ToastContentValue } from "@heroui/react";


import {
  Images,
  Video,
  BookUser,
  FolderOpen,
  FolderDown,
  Trash2,
  RefreshCw,
  Smartphone,
  CheckSquare,
  Square,
  FileText,
  PhoneIncoming,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, DeviceInfo, EMPTY_DEVICE } from "../lib/api";
import { parseContactQueryLine } from "../lib/contacts";
import { sanitizeDeviceFileName } from "../lib/devicePath";

/* ===== Backup endpoint constants ===== */
/** Photo source directory (PhonePhotoPath) */
const PHOTO_DIR = "/sdcard/DCIM/Camera/";
/** Photo extensions (GetPhonePhotoFiles; Raw subdirectory excluded) */
const PHOTO_EXTS = [".jpg", ".jpeg", ".png"];
/** Video source directory list (PhoneVideoPaths) */
const VIDEO_DIRS = [
  "/sdcard/DCIM/Camera/",
  "/sdcard/Movies/",
  "/sdcard/Videos/",
  "/sdcard/Pictures/Screenshots/",
  "/sdcard/Movies/ScreenRecord/",
  "/sdcard/Download/",
];
/** Video extensions (GetPhoneVideoFiles) */
const VIDEO_EXTS = [".mp4", ".avi", ".mov", ".mkv", ".3gp", ".webm"];

/** Device-returned names must be a single filename, never a path. */
const isSafeDeviceFileName = (name: string) =>
  name.length > 0 &&
  name.length <= 255 &&
  !/[\\/]/.test(name) &&
  !name.includes("..") &&
  !/[\u0000-\u001f:]/.test(name);

/** Contacts query URI (GenerateVcfOnPhone) */
const CONTACTS_QUERY = [
  "shell",
  "content",
  "query",
  "--uri",
  "content://com.android.contacts/data/phones",
  "--projection",
  "display_name:data1",
];

type Mode = "photos" | "videos" | "contacts";

interface FileItem {
  /** Full path on the device (photos: directory + file name; videos: already a full path) */
  phonePath: string;
  /** Local saved file name */
  name: string;
  selected: boolean;
}

interface ContactRow {
  name: string;
  phone: string;
}

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

function hasExt(name: string, exts: string[]) {
  const n = name.toLowerCase();
  return isSafeDeviceFileName(name) && exts.some((e) => n.endsWith(e));
}

export default function Backup() {
  const [dev, setDev] = useState<DeviceInfo>(EMPTY_DEVICE);
  const [adbPath, setAdbPath] = useState<string | null>(null);
  const [adbPending, setAdbPending] = useState(false);
  const [mode, setMode] = useState<Mode>("photos");
  const [files, setFiles] = useState<FileItem[]>([]);
  const [loadingList, setLoadingList] = useState(false);
  const [destDir, setDestDir] = useState("");
  const [running, setRunning] = useState(false);
  const [done, setDone] = useState(0);
  const [total, setTotal] = useState(0);
  const [contacts, setContacts] = useState<ContactRow[]>([]);
  const [vcfPath, setVcfPath] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);

  /* ===== Page-level toast queue (mounted under the page-root ToastProvider) ===== */
  const [toastQueue] = useState(() => new ToastQueue<ToastContentValue>());
  const toastOk = useCallback((title: string, description?: string) => {
    toastQueue.add({ title, description, variant: "success" }, { timeout: 3500 });
  }, [toastQueue]);
  const toastDanger = useCallback((title: string, description?: string) => {
    toastQueue.add({ title, description, variant: "danger" }, { timeout: 5000 });
  }, [toastQueue]);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    api
      .deviceRefresh()
      .then(setDev)
      .catch(() => setDev(EMPTY_DEVICE));
  }, []);

  /** Resolve the adb path (toolPaths wrapper) */
  const ensureAdb = useCallback(async (): Promise<string | null> => {
    if (adbPath) return adbPath;
    setAdbPending(true);
    try {
      const r = await api.toolPaths();
      if (r?.adb) {
        setAdbPath(r.adb);
        pushLog("success", `ADB：${r.adb}`);
        return r.adb;
      }
      pushLog("warn", "tool.paths 未返回 adb 路径");
      return null;
    } catch (e) {
      pushLog("error", `获取 ADB 路径失败：${(e as Error).message}`);
      return null;
    } finally {
      setAdbPending(false);
    }
  }, [adbPath, pushLog]);

  /* ===== Photo/video file list (adb shell ls) ===== */
  const loadList = async () => {
    const adb = await ensureAdb();
    if (!adb) return;
    setLoadingList(true);
    setFiles([]);
    const items: FileItem[] = [];
    try {
      if (mode === "photos") {
        pushLog("info", `正在列出 ${PHOTO_DIR} ...`);
        const r = await api.exec(adb, ["shell", "ls", PHOTO_DIR]);
        for (const line of (r.out || "").split(/\r?\n/)) {
          const name = line.trim();
          if (!name) continue;
          if (name.toLowerCase() === "raw") continue;
          if (hasExt(name, PHOTO_EXTS)) items.push({ phonePath: PHOTO_DIR + name, name, selected: false });
        }
      } else {
        for (const dir of VIDEO_DIRS) {
          try {
            pushLog("info", `正在列出 ${dir} ...`);
            const r = await api.exec(adb, ["shell", "ls", dir]);
            if (r.code !== 0 || (r.out || "").includes("No such file")) continue;
            for (const line of (r.out || "").split(/\r?\n/)) {
              const name = line.trim();
              if (!name || !hasExt(name, VIDEO_EXTS)) continue;
              items.push({ phonePath: dir + name, name, selected: false });
            }
          } catch {
            /* Continue after a single directory failure */
          }
        }
      }
      setFiles(items);
      pushLog(
        items.length ? "success" : "warn",
        items.length
          ? `共列出 ${items.length} 个${mode === "photos" ? "图片" : "视频"}文件`
          : "未找到匹配的文件"
      );
    } catch (e) {
      pushLog("error", `列出文件失败：${(e as Error).message}`);
    }
    setLoadingList(false);
  };

  const setAll = (v: boolean) => setFiles((fs) => fs.map((f) => ({ ...f, selected: v })));

  /* ===== Backup execution (adb pull one file at a time) ===== */
  const startBackup = async () => {
    const selected = files.filter((f) => f.selected);
    if (selected.length === 0) {
      pushLog("warn", `请先勾选要备份的${mode === "photos" ? "图片" : "视频"}`);
      return;
    }
    let targetDir = destDir;
    if (!targetDir) {
      const r = await api.folderPick(`选择${mode === "photos" ? "图片" : "视频"}保存位置`);
      if (!r?.path) return;
      targetDir = r.path;
      setDestDir(targetDir);
    }
    const adb = await ensureAdb();
    if (!adb) return;

    setRunning(true);
    setDone(0);
    setTotal(selected.length);
    let okCount = 0;
    const fails: string[] = [];
    pushLog("info", `开始备份 ${selected.length} 个文件到 ${targetDir} ...`);

    for (const f of selected) {
      const localPath = `${targetDir.replace(/[\\/]+$/, "")}\\${f.name}`;
      try {
        const r = await api.exec(adb, ["pull", f.phonePath, localPath]);
        if (r.code === 0) {
          okCount++;
          pushLog("success", `✓ ${f.name}`);
        } else {
          fails.push(f.name);
          pushLog("error", `✗ ${f.name}：${(r.err || r.out || "未知错误").trim()}`);
        }
      } catch (e) {
        fails.push(f.name);
        pushLog("error", `✗ ${f.name}：${(e as Error).message}`);
      }
      setDone((d) => d + 1);
    }

    pushLog(
      fails.length === 0 ? "success" : "warn",
      `备份完成：成功 ${okCount}，失败 ${fails.length}，保存到 ${targetDir}`
    );
    if (fails.length === 0) {
      toastOk(`备份完成：成功 ${okCount} 个文件`);
    } else {
      toastDanger(`备份部分失败：成功 ${okCount}，失败 ${fails.length}`, targetDir);
    }
    setRunning(false);
  };

  /* ===== Contacts: read entries (adb content query) ===== */
  const readContacts = async () => {
    const adb = await ensureAdb();
    if (!adb) return;
    setRunning(true);
    pushLog("info", "正在从手机读取联系人数据...");
    try {
      const r = await api.exec(adb, CONTACTS_QUERY);
      const rows: ContactRow[] = [];
      for (const line of (r.out || "").split(/\r?\n/)) {
        const parsed = parseContactQueryLine(line);
        if (parsed) rows.push(parsed);
      }
      setContacts(rows);
      pushLog(rows.length ? "success" : "warn", `读取到 ${rows.length} 个联系人`);
    } catch (e) {
      pushLog("error", `读取联系人失败：${(e as Error).message}`);
    }
    setRunning(false);
  };

  /* ===== Contacts restore: pick the VCF file ===== */
  const pickVcf = async () => {
    const r = await api.filePick("选择要恢复的通讯录文件", "VCF 文件 (*.vcf)|*.vcf|所有文件 (*.*)|*.*");
    if (r?.path) {
      setVcfPath(r.path);
      pushLog("info", `已选择 ${r.path}`);
    }
  };

  /* ===== Contacts restore: adb push the VCF to /sdcard/ ===== */
  const uploadVcf = async () => {
    if (!vcfPath) {
      pushLog("warn", "请先选择要还原的 .vcf 文件");
      return;
    }
    const adb = await ensureAdb();
    if (!adb) return;
    const rawName = vcfPath.split(/[\\/]/).pop() || "contacts.vcf";
    const fileName = sanitizeDeviceFileName(rawName);
    if (fileName !== rawName) {
      pushLog("warn", "文件名含非法字符，已回退为 contacts.vcf");
    }
    setRunning(true);
    pushLog("info", `正在上传 ${fileName} 到手机 /sdcard/ ...`);
    try {
      const up = await api.exec(adb, ["push", vcfPath, `/sdcard/${fileName}`], "ADB-TRANSFER");
      if (up.code === 0 && !(up.err || "").includes("error")) {
        pushLog("success", `通讯录文件已上传到手机 /sdcard/${fileName}，请在手机上打开导入`);
      } else {
        pushLog("error", `上传失败：${(up.err || up.out || "未知错误").trim()}`);
      }
    } catch (e) {
      pushLog("error", `上传失败：${(e as Error).message}`);
    }
    setRunning(false);
  };

  /* ===== Contacts VCF export (content query builds the VCF, push/pull, then parse VCARD count) ===== */
  const exportVcf = async () => {
    const r = await api.folderPick("选择 VCF 保存位置");
    if (!r?.path) return;
    const savePath = `${r.path.replace(/[\\/]+$/, "")}\\contacts.vcf`;
    setRunning(true);
    pushLog("info", "正在从手机导出通讯录 VCF ...");
    try {
      const res = await api.contactsExportVcf(savePath);
      if (res.ok) {
        pushLog("success", `通讯录导出成功：共 ${res.count} 个联系人，已保存到 ${savePath}`);
        toastOk(`通讯录导出成功：${res.count} 个联系人`, savePath);
      } else {
        pushLog("error", `导出失败：${res.error || "未知错误"}`);
        toastDanger("通讯录导出失败", res.error || "未知错误");
      }
    } catch (e) {
      pushLog("error", `导出失败：${(e as Error).message}`);
      toastDanger("通讯录导出失败", (e as Error).message);
    }
    setRunning(false);
  };

  const selectedCount = files.filter((f) => f.selected).length;
  const percent = total > 0 ? (done / total) * 100 : 0;
  const adbChip: "default" | "success" | "warning" = adbPath
    ? "success"
    : adbPending
      ? "warning"
      : "default";

  return (
    <>
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header: title on the left, status group on the right */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">备份助手</h1>
          <p className="page-subtitle">
            通过 ADB 拉取手机照片、视频，导出与还原通讯录
          </p>
        </div>
        <div className="flex items-center gap-2">
          <Chip color={dev.connected ? "success" : "default"} variant="soft" size="md">
            <Smartphone size={13} className="mr-1" />
            {dev.connected ? dev.serial || "ADB 已连接" : "ADB 未连接"}
          </Chip>
          <Chip color={adbChip} variant="soft" size="md">
            {adbPath ? "ADB 就绪" : "ADB 未配置"}
          </Chip>
        </div>
      </div>

      <div className="flex min-h-0 flex-col gap-4">
        <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-4">
          {/* ===== Main column: core content (tabs + list) ===== */}
          <Card className="flex min-w-0 flex-col">
            <Card.Header className="flex-col items-stretch gap-3">
              <Tabs variant="secondary" selectedKey={mode} onSelectionChange={(k) => setMode(k as Mode)}>
                <Tabs.List aria-label="备份分类">
                  <Tabs.Tab id="photos">
                    <Images size={14} className="mr-1.5" />
                    照片备份
                  </Tabs.Tab>
                  <Tabs.Tab id="videos">
                    <Video size={14} className="mr-1.5" />
                    视频备份
                  </Tabs.Tab>
                  <Tabs.Tab id="contacts">
                    <BookUser size={14} className="mr-1.5" />
                    通讯录
                  </Tabs.Tab>
                </Tabs.List>
              </Tabs>
              {/* Secondary toolbar: right-aligned on the same row as its content */}
              <div className="flex items-center gap-2">
                {mode !== "contacts" ? (
                  <>
                    <Button variant="secondary" size="sm" onPress={loadList} isDisabled={loadingList || running}>
                      <RefreshCw size={13} className={loadingList ? "animate-spin" : ""} />
                      加载文件列表
                    </Button>
                    <Button variant="tertiary" size="sm" onPress={() => setAll(true)} isDisabled={files.length === 0}>
                      <CheckSquare size={13} />
                      全选
                    </Button>
                    <Button variant="tertiary" size="sm" onPress={() => setAll(false)} isDisabled={files.length === 0}>
                      <Square size={13} />
                      清除
                    </Button>
                    <Chip color="accent" variant="soft" size="sm" className="ml-auto">
                      已选 {selectedCount} / {files.length}
                    </Chip>
                  </>
                ) : (
                  <>
                    <Button variant="secondary" size="sm" onPress={readContacts} isDisabled={running}>
                      <RefreshCw size={13} />
                      读取联系人
                    </Button>
                  </>
                )}
              </div>
            </Card.Header>

            <Card.Content className="min-h-0 flex-1">
              {mode !== "contacts" ? (
                files.length === 0 ? (
                  <div className="flex h-full min-h-44 flex-col items-center justify-center gap-2 text-center">
                    {mode === "photos" ? (
                      <Images size={22} className="text-foreground/25" />
                    ) : (
                      <Video size={22} className="text-foreground/25" />
                    )}
                    <p className="text-[12.5px] text-foreground/45">
                      点击「加载文件列表」读取手机{mode === "photos" ? "照片" : "视频"}
                    </p>
                  </div>
                ) : (
                  <Table className="text-[12.5px]">
                    <Table.ScrollContainer className="overflow-auto">
                      <Table.Content
                        aria-label={mode === "photos" ? "照片文件列表" : "视频文件列表"}
                        selectionMode="multiple"
                        selectedKeys={new Set(files.filter((f) => f.selected).map((f) => f.phonePath))}
                        onSelectionChange={(keys) => {
                          const s =
                            keys === "all"
                              ? new Set(files.map((f) => f.phonePath))
                              : new Set(keys as Iterable<string>);
                          setFiles((fs) => fs.map((f) => ({ ...f, selected: s.has(f.phonePath) })));
                        }}
                      >
                        <Table.Header>
                          <Table.Column id="name">文件名</Table.Column>
                          {mode === "videos" && <Table.Column id="dir">来源目录</Table.Column>}
                        </Table.Header>
                        <Table.Body>
                          {files.map((f) => (
                            <Table.Row key={f.phonePath} id={f.phonePath}>
                              <Table.Cell>{f.name}</Table.Cell>
                              {mode === "videos" && (
                                <Table.Cell>{f.phonePath.replace(f.name, "")}</Table.Cell>
                              )}
                            </Table.Row>
                          ))}
                        </Table.Body>
                      </Table.Content>
                    </Table.ScrollContainer>
                  </Table>
                )
              ) : contacts.length === 0 ? (
                <div className="flex h-full min-h-44 flex-col items-center justify-center gap-2 text-center">
                  <BookUser size={22} className="text-foreground/25" />
                  <p className="text-[12.5px] text-foreground/45">
                    点击「读取联系人」通过 adb content query 拉取手机通讯录
                  </p>
                </div>
              ) : (
                <Table className="text-[12.5px]">
                  <Table.ScrollContainer className="overflow-auto">
                    <Table.Content aria-label="联系人列表">
                      <Table.Header>
                        <Table.Column id="name">姓名</Table.Column>
                        <Table.Column id="phone">电话</Table.Column>
                      </Table.Header>
                      <Table.Body>
                        {contacts.map((c, i) => (
                          <Table.Row key={i} id={String(i)}>
                            <Table.Cell>{c.name}</Table.Cell>
                            <Table.Cell>{c.phone}</Table.Cell>
                          </Table.Row>
                        ))}
                      </Table.Body>
                    </Table.Content>
                  </Table.ScrollContainer>
                </Table>
              )}
            </Card.Content>
          </Card>

          {/* ===== Side column: auxiliary/config area (≤320px) ===== */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                {mode === "photos" ? (
                  <Images size={16} className="text-accent" />
                ) : mode === "videos" ? (
                  <Video size={16} className="text-accent" />
                ) : (
                  <BookUser size={16} className="text-accent" />
                )}
                {mode === "photos" ? "照片备份设置" : mode === "videos" ? "视频备份设置" : "通讯录操作"}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-4">
              {mode !== "contacts" ? (
                <>
                  <p className="text-[12px] text-foreground/50">
                    源：{mode === "photos" ? PHOTO_DIR : "6 个媒体目录合并"} · 勾选文件后开始拉取
                  </p>
                  {/* Target directory: input flex-1, browse button right-aligned on the same row */}
                  <div className="flex items-end gap-2">
                    <TextField value={destDir} onChange={setDestDir} isReadOnly className="min-w-0 flex-1">
                      <Label>备份保存目录</Label>
                      <Input placeholder="选择保存位置" />
                    </TextField>
                    <Button
                      variant="outline"
                      size="sm"
                      onPress={async () => {
                        const r = await api.folderPick(`选择${mode === "photos" ? "图片" : "视频"}保存位置`);
                        if (r?.path) {
                          setDestDir(r.path);
                          pushLog("info", `保存目录：${r.path}`);
                        }
                      }}
                    >
                      <FolderOpen size={14} />
                      浏览
                    </Button>
                  </div>
                  {/* Primary action: primary md fullWidth, at card bottom */}
                  <Button
                    variant="primary"
                    size="md"
                    fullWidth
                    onPress={startBackup}
                    isDisabled={running || files.length === 0}
                  >
                    <FolderDown size={15} />
                    备份选中{mode === "photos" ? "图片" : "视频"}（{selectedCount}）
                  </Button>
                </>
              ) : (
                <>
                  <p className="text-[12px] text-foreground/50">
                    导出：查询手机联系人并生成 VCF 到本地；还原：push VCF 到手机 /sdcard/ 后手动导入
                  </p>
                  {/* Restore: VCF input + pick button right-aligned on the same row */}
                  <div className="flex items-end gap-2">
                    <TextField value={vcfPath} onChange={setVcfPath} isReadOnly className="min-w-0 flex-1">
                      <Label>要还原的通讯录文件（.vcf）</Label>
                      <Input placeholder="选择本地 VCF 文件" />
                    </TextField>
                    <Button variant="outline" size="sm" onPress={pickVcf} aria-label="选择 VCF">
                      <FolderOpen size={14} />
                      浏览
                    </Button>
                  </div>
                  <Button variant="secondary" size="sm" fullWidth onPress={uploadVcf} isDisabled={running}>
                    <PhoneIncoming size={14} />
                    上传到手机 /sdcard/
                  </Button>
                  {/* Primary action: export VCF */}
                  <Button variant="primary" size="md" fullWidth onPress={exportVcf} isDisabled={running}>
                    <FolderDown size={15} />
                    导出为 VCF
                  </Button>
                </>
              )}
            </Card.Content>
          </Card>
        </div>

        {/* ===== Bottom full-width log bar (progress embedded in the header) ===== */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center gap-3 border-b border-foreground/10 px-3 py-2">
            <FileText size={14} className="text-accent" />
            <span className="text-[13px] font-medium">日志</span>
            <div className="flex flex-1 items-center gap-2">
              <ProgressBar
                value={percent}
                color={total > 0 && done >= total ? "success" : "accent"}
                size="sm"
                className="flex-1"
              />
              <span className="w-24 text-right text-[11px] text-foreground/55">
                {total > 0 ? (done >= total ? `完成 ${done}/${total}` : `${done}/${total}`) : running ? "处理中" : "待机"}
              </span>
            </div>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => setLogs([])}
              aria-label="清空日志"
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log h-44 overflow-y-auto rounded-b-2xl bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <PageEmpty title="暂无日志" hint="操作日志将在此显示" />
            ) : (
              logs.map((l, i) => (
                <p
                  key={i}
                  className={
                    l.level === "success"
                      ? "text-success"
                      : l.level === "warn"
                        ? "text-warning"
                        : l.level === "error"
                          ? "text-danger"
                          : "text-foreground/70"
                  }
                >
                  {l.text}
                </p>
              ))
            )}
          </div>
        </div>
      </div>
    </div>
    <ToastProvider placement="top" queue={toastQueue} />
    </>
  );
}
