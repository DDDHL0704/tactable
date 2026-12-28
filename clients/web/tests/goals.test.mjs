// 常驻的任务目标和“现在等谁”。
// 跑法：cd clients/web && npm test
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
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
const load = (path) => vite.ssrLoadModule(path);
const { missionPackage: pkg, missionView, landView } = await load("/src/table/missionFixture.ts");
const { GoalBoard } = await load("/src/table/GoalBoard.tsx");
const { breakables, woundedHeroes } = await load("/src/table/goals.ts");
const { leadOf } = await load("/src/table/awaiting.ts");

const tokenDefs = new Map(pkg.tokens.map((t) => [t.id, t]));
const isHero = (id) => pkg.units.find((u) => u.id === id)?.strain != null;
const name = (s) => (s === "p1" ? "指挥官方" : "英雄方");
const board = (view) =>
  renderToStaticMarkup(createElement(GoalBoard, { view, me: view.you ?? "p1", name, tokenDefs, isHero }))
    .replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();

test("双方目标都写出来，自己一方在前；服务器给了进度就写做到几分之几", () => {
  const text = board(missionView("p2"));
  assert.match(text, /^英雄方 摧毁四台终端。 摧毁终端 1\/4 指挥官方 守到第 6 回合结束.* 英雄负伤 1\/4/);
  assert.match(text, /终端还剩 3 个 生命 3\/7 7\/7 ×2/);
  // 进度里已经有负伤人数，不再写第二遍。
  assert.equal(text.match(/负伤/g).length, 2);
});

test("服务器没给进度时，还是看得到剩几台、几位英雄负伤", () => {
  const text = board(missionView("p1"));
  assert.match(text, /^指挥官方 .* 英雄方 摧毁四台终端。 终端还剩 3 个 .* 英雄负伤 1\/4$/);
  assert.equal(board({ ...missionView("p1"), story: null }), "");
  // 只给了英雄方的进度时，几位英雄负伤照样写。
  const v = missionView("p2");
  assert.match(board({ ...v, story: { ...v.story, progress: v.story.progress.filter((p) => p.seat === "p2") } }), /摧毁终端 1\/4 .* 英雄负伤 1\/4$/);
});

test("盖着的标记不说有几点生命，打满伤害留在原地的不算剩下的", () => {
  const v = missionView("p2");
  const tokens = v.tokens.map((t) => (t.id === "term0" ? { ...t, faceUp: false } : t.id === "term1" ? { ...t, damage: 7, incapacitated: true } : t));
  assert.deepEqual(breakables({ ...v, tokens }, tokenDefs), [{ name: "终端", ids: ["term2"], left: 1, hp: [{ now: 7, max: 7, count: 1 }] }]);
  assert.equal(woundedHeroes({ ...v, mode: "skirmish" }, isHero), null);
});

test("状态条打头写现在等谁：我、对方在行动、对方在选什么", () => {
  assert.deepEqual(leadOf(missionView("p2"), name), { who: "p2", mine: true, text: "轮到你" });
  assert.deepEqual(leadOf(missionView("p1"), name), { who: "p2", mine: false, text: "等英雄方行动" });
  const pick = landView();
  assert.equal(leadOf(pick, name).text, "轮到你选");
  assert.equal(leadOf({ ...pick, you: "p2" }, name).text, "等指挥官方选重装兵的落点");
  // 牵涉暗牌时服务器不给说明，只写在选。
  const secret = { ...pick, you: "p2", action: { ...pick.action, choice: { optionCount: 0 } } };
  assert.equal(leadOf(secret, name).text, "等指挥官方选择");
  assert.equal(leadOf({ ...pick, you: null }, name).mine, false);
});

test("还没轮到激活、任务已有结局时不写", () => {
  const v = missionView("p2");
  assert.equal(leadOf({ ...v, activation: null, phase: "status" }, name), null);
  assert.equal(leadOf({ ...v, story: { ...v.story, result: { id: "r", winner: "p2" } } }, name), null);
  const idle = { ...v, activation: null, action: { ...v.action, activationId: null, figureId: null, activeSeat: "p1" } };
  assert.equal(leadOf(idle, name).text, "等指挥官方激活");
  assert.equal(leadOf({ ...idle, you: "p1" }, name).text, "轮到你激活");
});
