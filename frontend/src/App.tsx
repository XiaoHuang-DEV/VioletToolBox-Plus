import { lazy, Suspense, useEffect, useState, Component, type ReactNode } from "react";
import TitleBar from "./components/TitleBar";
import NoticeBanner from "./components/NoticeBanner";
import Sidebar from "./components/Sidebar";
import { useI18n } from "./i18n";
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

// Route-level failure view. A hook consumer, so the text follows the UI language
// even though the boundary that renders it is a class component.
function PageErrorView({ error, onReload }: { error: Error; onReload: () => void }) {
  const { t } = useI18n();
  return (
    <div className="flex h-full flex-col items-center justify-center gap-3 px-6 text-center">
      <div className="text-lg font-semibold">{t("common.pageLoadFailed")}</div>
      <div className="max-w-xl break-all text-sm text-foreground/60">{error.message}</div>
      <button
        className="rounded-md bg-accent px-4 py-2 text-sm text-accent-foreground"
        onClick={onReload}
      >
        {t("common.reload")}
      </button>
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
    const { error } = this.state;
    if (!error) return this.props.children;
    return (
      <PageErrorView
        error={error}
        onReload={() => {
          this.setState({ error: null });
          window.location.reload();
        }}
      />
    );
  }
}

function routeFromHash(): string {
  const h = window.location.hash.replace(/^#\//, "");
  return h in ROUTES ? h : "home";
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
