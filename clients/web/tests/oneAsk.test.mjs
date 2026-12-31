// 两问并成一问：摆的是后一问的选项，交的时候带 combined；攻击那两种不在这里换。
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
const { answersBoth, oneAsk } = await vite.ssrLoadModule("/src/table/oneAsk.ts");
const { askView } = await vite.ssrLoadModule("/src/table/askFixture.ts");
const { landings } = await vite.ssrLoadModule("/src/table/landing.ts");

test("给移动点：直接摆人名，替谁选的还是给的那位", () => {
  const v = askView("gift");
  const c = oneAsk(v).action.choice;
  assert.equal(c.id, v.action.choice.id);
  assert.deepEqual(c.options.map((o) => o.id), ["mf0", "mf2", "mf3", "skip"]);
  assert.equal(c.prompt, "横置此牌，给谁 2 移动点？");
  assert.ok(answersBoth(c));
});

test("立即移动：亮格带花费，两个按钮留着", () => {
  const c = oneAsk(askView("dash")).action.choice;
  const list = landings(c, { w: 1, h: 1 });
  assert.ok(list.length > 3 && list.every((l) => l.moveCost.cost > 0));
  assert.deepEqual(c.options.slice(-2).map((o) => o.id), ["stay", "skip"]);
});

test("没有合并、攻击的合并和等对方时原样不动", () => {
  const v = askView("strike");
  assert.equal(oneAsk(v), v);
  const g = askView("gift");
  const hit = { ...g, action: { ...g.action, choice: { ...g.action.choice, combined: { ...g.action.choice.combined, kind: "counterattack" } } } };
  assert.equal(oneAsk(hit), hit);
  assert.equal(answersBoth(hit.action.choice), false);
  const wait = { ...g, action: { ...g.action, choice: { optionCount: 2 } } };
  assert.equal(oneAsk(wait), wait);
});
