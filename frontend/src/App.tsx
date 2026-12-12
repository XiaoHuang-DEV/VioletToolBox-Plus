import { lazy, Suspense, useEffect, useState, Component, type ReactNode } from "react";
import TitleBar from "./components/TitleBar";
import NoticeBanner from "./components/NoticeBanner";
import Sidebar from "./components/Sidebar";
import { clearAllActiveWatchdogs } from "./lib/awaitDone";

// Startup speed: every page, including Home, is lazy-loaded on demand; the first
// paint only parses the shell, then the active route chunk loads in parallel.
const Home = lazy(() => import("./pages/Home"));
const Cast = lazy(() => import("./pages/Cast"));
const MCPAgent = lazy(() => import("./pages/MCPAgent"));
const BasicFlash = lazy(() => import("./pages/BasicFlash"));
const VisualFlash = lazy(() => import("./pages/VisualFlash"));
const OugaFlash = lazy(() => import("./pages/OugaFlash"));
const OugaTools = lazy(() => import("./pages/OugaTools"));
const OplusEdl = lazy(() => import("./pages/OplusEdl"));
const GenericEdl = lazy(() => import("./pages/GenericEdl"));
const Coloros = lazy(() => import("./pages/Coloros"));
const Module = lazy(() => import("./pages/Module"));
const Download = lazy(() => import("./pages/Download"));
const Transfer = lazy(() => import("./pages/Transfer"));
const Repair = lazy(() => import("./pages/Repair"));
const RootPatch = lazy(() => import("./pages/RootPatch"));
const AvbTools = lazy(() => import("./pages/AvbTools"));
const AppMgr = lazy(() => import("./pages/AppMgr"));
const Android = lazy(() => import("./pages/Android"));
const Payload = lazy(() => import("./pages/Payload"));
const Backup = lazy(() => import("./pages/Backup"));
const DownloadZone = lazy(() => import("./pages/DownloadZone"));
const Rom = lazy(() => import("./pages/Rom"));
const About = lazy(() => import("./pages/About"));

const PAGE_LABEL: Record<string, string> = {
  home: "主页",
  cast: "投屏",
  ai: "Agent 接入",
  "basic-flash": "基本刷入",
  "visual-flash": "可视刷写",
  "ouga-flash": "欧加线刷",
  "ouga-tools": "欧加工具",
  "oplus-edl": "欧加 EDL",
  "generic-edl": "通用 EDL",
  coloros: "降级助手",
  module: "模块专区",
  download: "断点续传",
  transfer: "文件传输",
  repair: "脱机修补",
  "root-patch": "ROOT 修补",
  "avb-tools": "AVB 工具",
  "app-mgr": "应用管理",
  android: "安卓通用",
  payload: "Payload",
  backup: "备份助手",
  "download-zone": "下载专区",
  rom: "ROM 专区",
  about: "关于",
};

const ROUTES: Record<string, React.ComponentType> = {
  home: Home,
  cast: Cast,
  ai: MCPAgent,
  "basic-flash": BasicFlash,
  "visual-flash": VisualFlash,
  "ouga-flash": OugaFlash,
  "ouga-tools": OugaTools,
  "oplus-edl": OplusEdl,
  "generic-edl": GenericEdl,
  coloros: Coloros,
  module: Module,
  download: Download,
  transfer: Transfer,
  repair: Repair,
  "root-patch": RootPatch,
  "avb-tools": AvbTools,
  "app-mgr": AppMgr,
  android: Android,
  payload: Payload,
  backup: Backup,
  "download-zone": DownloadZone,
  rom: Rom,
  about: About,
};

// Route-switch loading skeleton: lightweight placeholder to avoid a white flash.
function PageFallback() {
  return (
    <div className="flex h-full items-center justify-center bg-background">
      <div className="h-8 w-8 animate-spin rounded-full border-2 border-accent/30 border-t-accent" />
    </div>
  );
}

// Route-level error boundary: a failed lazy chunk or page exception must not white-screen the shell.
class PageErrorBoundary extends Component<{ children: ReactNode }, { error: Error | null }> {
  state = { error: null as Error | null };

  componentDidCatch(error: Error) {
    this.setState({ error });
    console.error("[page-error]", error);
  }

  render() {
    if (!this.state.error) return this.props.children;
    return (
      <div className="flex h-full flex-col items-center justify-center gap-3 px-6 text-center">
        <div className="text-lg font-semibold">页面加载失败</div>
        <div className="max-w-xl break-all text-sm text-foreground/60">
          {this.state.error.message}
        </div>
        <button
          className="rounded-md bg-accent px-4 py-2 text-sm text-accent-foreground"
          onClick={() => {
            this.setState({ error: null });
            window.location.reload();
          }}
        >
          重新加载
        </button>
      </div>
    );
  }
}

function routeFromHash(): string {
  const h = window.location.hash.replace(/^#\//, "");
  return h in PAGE_LABEL ? h : "home";
}

export default function App() {
  const [route, setRoute] = useState(routeFromHash);

  // Allow external navigation (e.g. an MCP client) to switch pages after writing the hash.
  useEffect(() => {
    const onHash = () => {
      const next = routeFromHash();
      clearAllActiveWatchdogs();
      setRoute(next);
    };
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);

  const navigate = (next: string) => {
    if (next !== route) clearAllActiveWatchdogs();
    setRoute(next);
    window.location.hash = "/" + next;
  };

  const Page = ROUTES[route] ?? Home;

  return (
    <div className="flex h-full flex-col bg-background text-foreground">
      <TitleBar />
      <NoticeBanner />
      <div className="flex min-h-0 flex-1">
        <Sidebar active={route} onSelect={navigate} />
        <main className="min-w-0 flex-1 overflow-x-hidden overflow-y-auto">
          <Suspense fallback={<PageFallback />}>
            <PageErrorBoundary key={route}>
              <Page />
            </PageErrorBoundary>
          </Suspense>
        </main>
      </div>
    </div>
  );
}
