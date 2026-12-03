import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";

export default defineConfig({
  plugins: [react(), tailwindcss()],
  base: "./",
  build: {
    outDir: "../dist/webui",
    emptyOutDir: true,
    target: "chrome155",
  },
  server: {
    port: 5173,
    strictPort: false,
  },
});
