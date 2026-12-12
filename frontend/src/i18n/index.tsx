import {
  createContext,
  useCallback,
  useContext,
  useMemo,
  useState,
  type ReactNode,
} from "react";
import { zh, type Lang, type Translation } from "./zh";
import en from "./en";

const DICTS: Record<Lang, Translation> = { zh, en };

// Fixed localStorage key; unknown or missing values fall back to zh.
const STORAGE_KEY = "vt.ui-language";

export type I18nKey = keyof Translation;
export type InterpolateParams = Record<string, string | number | undefined>;

interface I18nValue {
  lang: Lang;
  setLang: (lang: Lang) => void;
  t: (key: I18nKey, params?: InterpolateParams) => string;
}

const I18nContext = createContext<I18nValue | null>(null);

function readStoredLang(): Lang {
  try {
    return localStorage.getItem(STORAGE_KEY) === "en" ? "en" : "zh";
  } catch {
    return "zh";
  }
}

// Replace {name} placeholders with provided values; leave unknown tokens intact
// so a missing parameter never silently drops the text.
export function interpolate(template: string, params?: InterpolateParams): string {
  if (!params) return template;
  return template.replace(/\{(\w+)\}/g, (match, name: string) =>
    params[name] === undefined ? match : String(params[name])
  );
}

export function I18nProvider({ children }: { children: ReactNode }) {
  const [lang, setLangState] = useState<Lang>(readStoredLang);

  const setLang = useCallback((next: Lang) => {
    setLangState(next);
    try {
      localStorage.setItem(STORAGE_KEY, next);
    } catch {
      /* Storage unavailable (private mode): keep the in-memory choice. */
    }
  }, []);

  const t = useCallback(
    (key: I18nKey, params?: InterpolateParams) => {
      const dict = DICTS[lang];
      const template = dict[key] ?? zh[key] ?? key;
      return interpolate(template, params);
    },
    [lang]
  );

  const value = useMemo<I18nValue>(() => ({ lang, setLang, t }), [lang, setLang, t]);

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nValue {
  const ctx = useContext(I18nContext);
  if (!ctx) throw new Error("useI18n must be used inside <I18nProvider>");
  return ctx;
}
