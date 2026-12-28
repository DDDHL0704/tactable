// 详情卡被新的掷骰收起以后，撤销掷骰不会让它自己弹回来。跑法：cd clients/web && npm test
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
const { afterRolls } = await vite.ssrLoadModule("/src/table/detailsOpen.ts");

/** 在最新掷骰是 at 时打开，之后画面上最新一次掷骰依次变成 seqs，返回每一步详情开没开。 */
const watch = (at, ...seqs) => {
  let opened = at;
  return seqs.map((seq) => (opened = afterRolls(opened, seq)) !== -1);
};

test("对方掷骰收起详情，撤销后仍然收着", () => {
  assert.deepEqual(watch(5, 5, 8, 5, 5), [true, false, false, false]);
  // 这一局的第一次掷骰被撤销，回到一次都没掷过。
  assert.deepEqual(watch(0, 0, 3, 0), [true, false, false]);
});

test("掷骰以后才打开的，撤销那次掷骰不收", () => {
  assert.deepEqual(watch(8, 8, 5), [true, true]);
});
