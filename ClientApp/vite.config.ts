import path from "node:path";
import { fileURLToPath } from "node:url";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

const appDirectory = path.dirname(fileURLToPath(import.meta.url));

export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: {
      "@": path.resolve(appDirectory, "src"),
    },
  },
  server: {
    proxy: {
      "/api": "http://localhost:5080",
      "/preview": "http://localhost:5080",
      "/embed": "http://localhost:5080",
      "/factsheet-runtime.js": "http://localhost:5080",
      "/vendor": "http://localhost:5080",
    },
  },
});
