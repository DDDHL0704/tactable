// 商店现价的用例（#1158）。前端没有单独的测试框架：用 Node 自带的 node:test，借项目已有的 Vite 把 TS 源码转好再测。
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
  // 只转一个文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { shopPrice } = await vite.ssrLoadModule("/src/campaign/shopPrice.ts");

const item = { cardDefId: "supply-crate", amount: 2 };

test("只给这一张减价，别的牌照原价", () => {
  assert.equal(shopPrice("supply-crate", 5, 0, item), 3);
  assert.equal(shopPrice("med-kit", 5, 0, item), 5);
});

test("和首笔减免叠加", () => {
  assert.equal(shopPrice("supply-crate", 8, 1, item), 5);
  assert.equal(shopPrice("med-kit", 8, 1, item), 7);
});

test("减到 0 为止，不出负数", () => {
  assert.equal(shopPrice("supply-crate", 2, 0, item), 0);
  assert.equal(shopPrice("supply-crate", 3, 4, item), 0);
});

test("没有单张减价时只看首笔减免", () => {
  assert.equal(shopPrice("supply-crate", 5, 0, null), 5);
  assert.equal(shopPrice("supply-crate", 5, 2, undefined), 3);
});
