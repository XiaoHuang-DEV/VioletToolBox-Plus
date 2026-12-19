/**
 * Language state and translation for modules that run outside React.
 *
 * Pure helpers (path validation, patch plans, watchdogs) must return wording at
 * call time, so they cannot read the provider context. They call `translate`
 * here instead; the provider owns the setting and forwards every change with
 * `setLang`, which keeps both views on the same language.
 */
import { zh, type Lang, type Translation } from "./zh.ts";

// Non-Chinese dictionaries ship as their own chunks: Chinese is the default UI
// language, so each translation is only fetched when a session actually uses it.
const loaded: Partial<Record<Lang, Translation>> = {};
const loads: Partial<Record<Lang, Promise<void>>> = {};

// Fixed localStorage key; unknown or missing values fall back to zh.
const STORAGE_KEY = "vt.ui-language";

export type I18nKey = keyof Translation;
export type InterpolateParams = Record<string, string | number | undefined>;

function normalizeLang(value: string | null): Lang {
  return value === "en" || value === "ja" ? value : "zh";
}

export function readStoredLang(): Lang {
  try {
    return normalizeLang(localStorage.getItem(STORAGE_KEY));
  } catch {
    return "zh";
  }
}

/**
 * Load the dictionary for `lang` when it is shipped separately. Resolves
 * immediately for the bundled Chinese dictionary and after a completed load
 * for English or Japanese; a failed load is not cached so a later call can retry.
 */
export function ensureLang(lang: Lang): Promise<void> {
  if (lang === "zh" || loaded[lang] !== undefined) return Promise.resolve();
  if (loads[lang] === undefined) {
    const loader: Promise<{ default: Translation }> =
      lang === "en" ? import("./en.ts") : import("./ja.ts");
    const load = loader.then(
      (mod) => {
        loaded[lang] = mod.default;
      },
      (error: unknown) => {
        delete loads[lang];
        throw error;
      }
    );
    loads[lang] = load;
  }
  return loads[lang];
}

// Resolved once at import; Node-side tests have no storage and land on zh.
let currentLang: Lang = readStoredLang();

/** Replace {name} placeholders with provided values; leave unknown tokens intact
 * so a missing parameter never silently drops the text. */
export function interpolate(template: string, params?: InterpolateParams): string {
  if (!params) return template;
  return template.replace(/\{(\w+)\}/g, (match, name: string) =>
    params[name] === undefined ? match : String(params[name])
  );
}

/**
 * Look a key up in the given language, falling back to zh and then to the key
 * itself so a missing entry still renders something identifiable.
 */
export function resolve(lang: Lang, key: I18nKey, params?: InterpolateParams): string {
  const dict = loaded[lang] ?? zh;
  const template = dict[key] ?? zh[key] ?? key;
  return interpolate(template, params);
}

/** Translate with the language last set by the provider. */
export function translate(key: I18nKey, params?: InterpolateParams): string {
  return resolve(currentLang, key, params);
}

export function getLang(): Lang {
  return currentLang;
}

/** Switch the module-side language and persist it for the next launch. */
export function setLang(lang: Lang): void {
  currentLang = lang;
  try {
    localStorage.setItem(STORAGE_KEY, lang);
  } catch {
    /* Storage unavailable (private mode): keep the in-memory choice. */
  }
}
