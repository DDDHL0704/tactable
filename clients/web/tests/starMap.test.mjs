// 战役星图变窄时，当前这一站要不要滚回来（走查 08）。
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
const { pushedOut } = await vite.ssrLoadModule("/src/campaign/StoryCampaign.tsx");

test("变窄把当前站挤出画面，或者只剩半个，就滚回来", () => {
  // 走查里的数：星图宽 1000，当前站在 900，1280 宽时滚到 60、看得到 940，缩到 390 后只看得到 335。
  assert.equal(pushedOut(900, 60, 940, 335), true);
  assert.equal(pushedOut(900, 665, 335, 260), true);
});

test("还看得全、变宽了，都不动", () => {
  assert.equal(pushedOut(500, 332, 335, 300), false);
  assert.equal(pushedOut(900, 665, 335, 940), false);
});

test("玩家自己滑开的不抢", () => {
  assert.equal(pushedOut(900, 0, 335, 300), false);
  // 滑到只露出半个，再窄一点还是露着半个。
  assert.equal(pushedOut(900, 580, 335, 330), false);
});
