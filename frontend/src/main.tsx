import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./index.css";
import App from "./App";
import { I18nProvider } from "./i18n";

// Apply the persisted theme (localStorage) before render to avoid a light-frame flash; HeroUI themes are CSS-driven.
const savedTheme = localStorage.getItem("vtb-theme");
const theme = savedTheme === "dark" ? "dark" : "light";
document.documentElement.classList.add(theme);
document.documentElement.dataset.theme = theme;

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <I18nProvider>
      <App />
    </I18nProvider>
  </StrictMode>
);
