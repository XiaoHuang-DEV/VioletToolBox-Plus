import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./index.css";
import App from "./App";
import { I18nProvider } from "./i18n";
import { ensureLang, readStoredLang } from "./i18n/translate.ts";

// Apply the persisted theme (localStorage) before render to avoid a light-frame flash; HeroUI themes are CSS-driven.
const savedTheme = localStorage.getItem("vtb-theme");
const theme = savedTheme === "dark" ? "dark" : "light";
document.documentElement.classList.add(theme);
document.documentElement.dataset.theme = theme;

async function renderApp() {
  // Load a non-Chinese dictionary before the first render so an English or
  // Japanese session never flashes Chinese strings while the chunk arrives.
  const stored = readStoredLang();
  if (stored !== "zh") {
    try {
      await ensureLang(stored);
    } catch {
      /* Fall back to the bundled Chinese dictionary if the chunk cannot be read. */
    }
  }

  createRoot(document.getElementById("root")!).render(
    <StrictMode>
      <I18nProvider>
        <App />
      </I18nProvider>
    </StrictMode>
  );
}

void renderApp();
