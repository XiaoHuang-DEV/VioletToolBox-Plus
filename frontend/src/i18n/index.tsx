import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from "react";
import type { Lang } from "./zh";
import {
  getLang,
  resolve,
  setLang as setModuleLang,
  type I18nKey,
  type InterpolateParams,
} from "./translate.ts";

export type { I18nKey, InterpolateParams };
export { interpolate } from "./translate.ts";

interface I18nValue {
  lang: Lang;
  setLang: (lang: Lang) => void;
  t: (key: I18nKey, params?: InterpolateParams) => string;
}

const I18nContext = createContext<I18nValue | null>(null);

export function I18nProvider({ children }: { children: ReactNode }) {
  const [lang, setLangReact] = useState<Lang>(getLang);

  // The module-side store is updated first so helpers outside React already
  // read the new language in the same pass that re-renders the tree.
  const setLang = useCallback((next: Lang) => {
    setModuleLang(next);
    setLangReact(next);
  }, []);

  // Keep the document language in step so fonts, line breaking and screen
  // readers follow the interface language rather than the static index.html.
  useEffect(() => {
    document.documentElement.lang = lang === "en" ? "en" : "zh-CN";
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
