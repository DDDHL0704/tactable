import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// 开发时把 /api 和 /hubs 代理到后端（默认 5288），前后端同源，后端不用配 CORS。
// 配置文件跑在 Node 里，但不为一个环境变量引入 @types/node。
const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env ?? {};
const backend = env.TACTABLE_API ?? "http://127.0.0.1:5288";

export default defineConfig({
  plugins: [react()],
  server: {
    host: "127.0.0.1",
    port: 5276,
    strictPort: true,
    proxy: {
      "/api": backend,
      "/hubs": { target: backend, ws: true },
    },
  },
  preview: { host: "127.0.0.1", port: 5277, strictPort: true },
});
