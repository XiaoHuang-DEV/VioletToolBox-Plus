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
    rollupOptions: {
      preserveEntrySignatures: false,
      output: {
        // Group icons once, and inline only tiny shared chunks into their
        // consumers so route switches need one or two requests instead of a
        // dozen without pulling lazy page code into the eager entry chunk.
        codeSplitting: {
          groups: [
            {
              name: "icons",
              test: /node_modules[\\/]lucide-react/,
            },
          ],
          experimentalInlineCommonChunks: {
            maxSize: 12 * 1024,
            maxDuplicatedSize: 120 * 1024,
          },
        },
      },
    },
  },
  server: {
    port: 5173,
    strictPort: false,
  },
});
