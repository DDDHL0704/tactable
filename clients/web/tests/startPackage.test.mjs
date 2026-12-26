// 大厅新对局默认选哪个内容包：带故事书的优先，不默认选演示包。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { firstWithBooks } = await vite.ssrLoadModule("/src/ui/startPackage.ts");

const packs = { demo: {}, empty: { storybooks: [] }, story: { storybooks: [{}] }, more: { storybooks: [{}] } };
const reader = (seen = []) => async (id) => {
  seen.push(id);
  if (!packs[id]) throw new Error("读不到");
  return packs[id];
};

test("选第一个带故事书的，找到就不再往下读", async () => {
  const seen = [];
  assert.equal(await firstWithBooks(["demo", "empty", "story", "more"], reader(seen)), "story");
  assert.deepEqual(seen, ["demo", "empty", "story"]);
});

test("都没有故事书就用第一个，读不到的跳过", async () => {
  assert.equal(await firstWithBooks(["demo", "empty"], reader()), "demo");
  assert.equal(await firstWithBooks(["gone", "story"], reader()), "story");
});

test("只有一个包时不用读", async () => {
  const seen = [];
  assert.equal(await firstWithBooks(["demo"], reader(seen)), "demo");
  assert.deepEqual(seen, []);
});
