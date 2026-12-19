import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  useTransition,
  type ReactNode,
} from "react";
import type { Lang } from "./zh";
import {
  ensureLang,
  getLang,
  resolve,
  setLang as setModuleLang,
  type I18nKey,
  type InterpolateParams,
} from "./translate.ts";

export type { I18nKey, InterpolateParams, Lang };
export { interpolate } from "./translate.ts";

interface I18nValue {
  lang: Lang;
  setLang: (lang: Lang) => void;
  t: (key: I18nKey, params?: InterpolateParams) => string;
}

const I18nContext = createContext<I18nValue | null>(null);

export function I18nProvider({ children }: { children: ReactNode }) {
  const [lang, setLangReact] = useState<Lang>(getLang);
  const [, startTransition] = useTransition();

  // The module-side store is updated first so helpers outside React already
  // read the new language in the same pass that re-renders the tree. Switching
  // to English or Japanese waits for its chunk, then commits as a transition
  // so the large text swap stays responsive.
  const setLang = useCallback((next: Lang) => {
    void ensureLang(next).then(
      () => {
        startTransition(() => {
          setModuleLang(next);
          setLangReact(next);
        });
      },
      () => {
        /* Dictionary chunk unavailable: keep the current language. */
      }
    );
  }, []);

  // Warm the other non-default dictionaries after the initial page settles so
  // the first language toggle is instant without competing with startup.
  useEffect(() => {
    let cancelled = false;
    const timers: number[] = [];
    for (const [index, other] of (["en", "ja"] as const).entries()) {
      if (other === lang) continue;
      timers.push(
        window.setTimeout(() => {
          if (!cancelled) void ensureLang(other).catch(() => {});
        }, 4200 + index * 350)
      );
    }
    return () => {
      cancelled = true;
      for (const id of timers) window.clearTimeout(id);
    };
  }, [lang]);

  // Keep the document language in step so fonts, line breaking and screen
  // readers follow the interface language rather than the static index.html.
  useEffect(() => {
    document.documentElement.lang = lang === "en" ? "en" : lang === "ja" ? "ja" : "zh-CN";
  }, [lang]);

  const t = useCallback(
    (key: I18nKey, params?: InterpolateParams) => resolve(lang, key, params),
    [lang]
  );

  const value = useMemo<I18nValue>(
    () => ({ lang, setLang, t }),
    [lang, setLang, t]
  );

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nValue {
  const ctx = useContext(I18nContext);
  if (!ctx) throw new Error("useI18n must be used inside <I18nProvider>");
  return ctx;
}
