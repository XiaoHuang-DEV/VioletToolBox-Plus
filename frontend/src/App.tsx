import {
  lazy,
  Suspense,
  useCallback,
  useEffect,
  useRef,
  useState,
  useTransition,
  Component,
  type ComponentType,
  type ReactNode,
} from "react";
import TitleBar from "./components/TitleBar";
import NoticeBanner from "./components/NoticeBanner";
import Sidebar from "./components/Sidebar";
import Home from "./pages/Home";
import { useI18n } from "./i18n";
import { clearAllActiveWatchdogs } from "./lib/awaitDone";

// The active page is imported eagerly so the first paint does not wait for a
// second chunk round-trip. Other pages stay split per route; their loaders are
// shared between React.lazy and idle/hover prefetch so switching is immediate.
const PAGE_LOADERS = {
  cast: () => import("./pages/Cast"),
  ai: () => import("./pages/MCPAgent"),
  "basic-flash": () => import("./pages/BasicFlash"),
  "visual-flash": () => import("./pages/VisualFlash"),
  "ouga-flash": () => import("./pages/OugaFlash"),
  "ouga-tools": () => import("./pages/OugaTools"),
  "oplus-edl": () => import("./pages/OplusEdl"),
  "generic-edl": () => import("./pages/GenericEdl"),
  coloros: () => import("./pages/Coloros"),
  module: () => import("./pages/Module"),
  download: () => import("./pages/Download"),
  transfer: () => import("./pages/Transfer"),
  repair: () => import("./pages/Repair"),
  "root-patch": () => import("./pages/RootPatch"),
  "avb-tools": () => import("./pages/AvbTools"),
  "app-mgr": () => import("./pages/AppMgr"),
  android: () => import("./pages/Android"),
  payload: () => import("./pages/Payload"),
  backup: () => import("./pages/Backup"),
  "download-zone": () => import("./pages/DownloadZone"),
  rom: () => import("./pages/Rom"),
  about: () => import("./pages/About"),
} as const;

type PageKey = keyof typeof PAGE_LOADERS;

const ROUTES: Record<string, ComponentType> = {
  home: Home,
};
for (const key of Object.keys(PAGE_LOADERS) as PageKey[]) {
  ROUTES[key] = lazy(PAGE_LOADERS[key]);
}

const PREFETCH_ORDER: PageKey[] = [
  "ai",
  "basic-flash",
  "visual-flash",
  "ouga-flash",
  "generic-edl",
  "module",
  "download-zone",
  "repair",
  "root-patch",
  "backup",
  "app-mgr",
  "android",
  "transfer",
  "download",
  "payload",
  "ouga-tools",
  "oplus-edl",
  "coloros",
  "avb-tools",
  "rom",
  "cast",
  "about",
];

const prefetched = new Set<string>();

function prefetchPage(key: string) {
  if (!(key in PAGE_LOADERS) || prefetched.has(key)) return;
  prefetched.add(key);
  const load = PAGE_LOADERS[key as PageKey];
  void load().catch(() => {
    // Allow a later hover/click to retry a failed chunk load.
    prefetched.delete(key);
  });
}

// Route-switch loading skeleton: lightweight placeholder to avoid a white flash.
function PageFallback() {
  return (
    <div className="flex h-full items-center justify-center bg-background">
      <div className="h-8 w-8 animate-spin rounded-full border-2 border-accent/30 border-t-accent" />
    </div>
  );
}

// Route-level failure view. A hook consumer, so the text follows the UI language
// even though the boundary that renders it is a class component. Raw error
// details stay in the console; the user only sees a generic message.
function PageErrorView({ onReload }: { onReload: () => void }) {
  const { t } = useI18n();
  return (
    <div className="flex h-full flex-col items-center justify-center gap-3 px-6 text-center">
      <div className="text-lg font-semibold">{t("common.pageLoadFailed")}</div>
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
  const [selected, setSelected] = useState(routeFromHash);
  const [, startTransition] = useTransition();
  const mainRef = useRef<HTMLElement | null>(null);
  const visitedRef = useRef<Set<string>>(new Set([routeFromHash()]));

  const switchRoute = useCallback((next: string) => {
    const target = next in ROUTES ? next : "home";
    setSelected(target);
    prefetchPage(target);
    // Already-rendered routes commit synchronously; first visits keep the old
    // page visible while the lazy chunk loads instead of flashing a spinner.
    if (visitedRef.current.has(target)) setRoute(target);
    else startTransition(() => setRoute(target));
  }, []);

  // Allow external navigation (e.g. an MCP client) to switch pages after writing the hash.
  useEffect(() => {
    const onHash = () => {
      const next = routeFromHash();
      clearAllActiveWatchdogs();
      switchRoute(next);
    };
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, [switchRoute]);

  // Warm remaining route chunks after the first interaction window, one every
  // ~300ms, so they never burst-download or compete with startup/bridge work.
  // Hover and focus prefetch any route immediately.
  useEffect(() => {
    let cancelled = false;
    let index = 0;
    let timer = 0;
    const step = () => {
      if (cancelled) return;
      const key = PREFETCH_ORDER[index++];
      if (!key) return;
      prefetchPage(key);
      timer = window.setTimeout(step, 300);
    };
    timer = window.setTimeout(step, 2600);
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, []);

  // Reset the scroll container after the new page commits, not while the old
  // page is still visible during a transition.
  useEffect(() => {
    visitedRef.current.add(route);
    mainRef.current?.scrollTo({ top: 0, behavior: "auto" });
  }, [route]);

  const navigate = (next: string) => {
    if (next === selected) return;
    clearAllActiveWatchdogs();
    switchRoute(next);
    window.location.hash = "/" + next;
  };

  const Page = ROUTES[route] ?? Home;

  return (
    <div className="flex h-full flex-col bg-background text-foreground">
      <TitleBar />
      <NoticeBanner />
      <div className="flex min-h-0 flex-1">
        <Sidebar active={selected} onSelect={navigate} onPrefetch={prefetchPage} />
        <main
          ref={mainRef}
          className="min-w-0 flex-1 overflow-x-hidden overflow-y-auto"
        >
          <Suspense fallback={<PageFallback />}>
            <PageErrorBoundary key={route}>
              <div className="page-enter min-h-full">
                <Page />
              </div>
            </PageErrorBoundary>
          </Suspense>
        </main>
      </div>
    </div>
  );
}