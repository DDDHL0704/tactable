// 属性名翻译的用例（合并检定写成“insight + tech”）。跑法：cd clients/web && npm test
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

const vite = await createServer({
  configFile: false,
  root: fileURLToPath(new URL("..", import.meta.url)),
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { attributeName } = await vite.ssrLoadModule("/src/table/labels.ts");

test("单项、合并检定都翻成中文，认不出的照原样", () => {
  assert.equal(attributeName("strength"), "力量");
  assert.equal(attributeName("insight + tech"), "洞察 + 技术");
  assert.equal(attributeName("insight+tech"), "洞察 + 技术");
  assert.equal(attributeName("luck"), "luck");
  assert.equal(attributeName(null), "属性");
});
