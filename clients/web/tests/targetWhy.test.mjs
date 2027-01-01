// 点了打不了的说一句为什么：话怎么写、线和挡着的东西画在哪。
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
const { stillAsking, whyMarks, whyText, worthSaying } = await vite.ssrLoadModule("/src/table/targetWhy.tsx");

const name = (id) => ({ guard: "护卫" })[id];
const say = (r, action = "attack") => whyText({ positionRelated: false, ...r }, action, name);
const figure = (id, x, y, w = 1, h = 1) => ({ id, x, y, w, h });

test("每种原因一句话，差多少写数", () => {
  assert.equal(say({ code: "distance", current: 5, limit: 2, missing: 3 }), "够不着，还差 3 格");
  assert.equal(say({ code: "distance" }), "够不着");
  assert.equal(say({ code: "distance", current: 2, limit: 4 }), "太近了，至少要离 4 格");
  assert.equal(say({ code: "sight", blocker: { kind: "figure", id: "guard" } }), "被护卫挡住了");
  assert.equal(say({ code: "sight", blocker: { kind: "wall", edgeId: "v:1,1" } }), "隔着墙");
  assert.equal(say({ code: "sight" }), "看不到");
  assert.equal(say({ code: "doorClosed" }), "隔着关上的门");
  assert.equal(say({ code: "protected", protectorId: "guard" }), "有护卫护着");
  // 看不见的护卫不报名字。
  assert.equal(say({ code: "protected", protectorId: "nobody" }), "有别的棋子护着");
  assert.equal(say({ code: "action", missing: 1 }), "行动不够，还差 1");
  assert.equal(say({ code: "used" }), "攻击这次用过了");
  assert.equal(say({ code: "used", sourceLabel: "开锁" }, "interact"), "开锁这次用过了");
  assert.equal(say({ code: "check", attribute: "tech" }, "interact"), "没有技术，做不了这个检定");
  assert.equal(say({ code: "ineligible" }, "interact"), "现在不能和它互动");
});

test("只是点一下敌人看资料时，跟位置无关的不说", () => {
  assert.equal(worthSaying({ code: "ineligible", positionRelated: false }, false), false);
  assert.equal(worthSaying({ code: "ineligible", positionRelated: false }, true), true);
  assert.equal(worthSaying({ code: "sight", positionRelated: true }, false), true);
});

const table = { figures: [figure("foe", 6, 2), figure("wide", 4, 2, 2, 1)], tokens: [], doors: [{ id: "gate", cx: 5, cy: 2.5, edgeIds: ["v:5,2", "v:5,3"] }] };
const me = figure("me", 1, 2, 2, 1);
const marks = (r, target = { kind: "figure", id: "foe" }) => whyMarks({ positionRelated: true, ...r }, me, target, table);

test("差几格写在线上，挡着的整个框出来，建议格写花几点", () => {
  const far = marks({ code: "distance", missing: 3, nearest: { x: 3, y: 2, cost: 2, usesMoveAction: true, path: [{ x: 2, y: 2, rotate: false }, { x: 3, y: 2, rotate: false }] } });
  assert.equal(far.line.by, "差 3 格");
  assert.deepEqual([far.line.from, far.line.to], [[2, 2.5], [6.5, 2.5]]);
  assert.deepEqual(far.step, { x: 3, y: 2, w: 2, h: 1, note: "2" });
  assert.deepEqual(marks({ code: "sight", blocker: { kind: "figure", id: "wide", x: 5, y: 2 } }).block.cells, [{ x: 4, y: 2 }, { x: 5, y: 2 }]);
  assert.deepEqual(marks({ code: "sight", blocker: { kind: "terrain", x: 3, y: 1 } }).block.cells, [{ x: 3, y: 1 }]);
  assert.deepEqual(marks({ code: "doorClosed", blocker: { kind: "door", id: "gate", edgeId: "v:5,2" } }).block.edges, ["v:5,2", "v:5,3"]);
  assert.deepEqual(marks({ code: "sight", blocker: { kind: "wall", edgeId: "v:9,9" } }).block.edges, ["v:9,9"]);
});

test("建议格就在线上时，“差几格”让到旁边；线太短让不开就不写", () => {
  const near = { x: 3, y: 2, cost: 2, usesMoveAction: false, path: [{ x: 3, y: 2, rotate: false }] };
  assert.equal(marks({ code: "distance", missing: 3 }).line.mid, 0.5);
  assert.equal(marks({ code: "distance", missing: 3, nearest: near }).line.named, false);
  const far = whyMarks({ code: "distance", positionRelated: true, missing: 4, nearest: { ...near, x: 5 } }, me, { kind: "figure", id: "foe" }, { ...table, figures: [figure("foe", 12, 2)] }).line;
  assert.ok(far.named && Math.abs(far.from[0] + (far.to[0] - far.from[0]) * far.mid - 6) > 1.7);
});

test("建议转个方向的，底座横竖对调；和位置无关的不连线", () => {
  assert.deepEqual(marks({ code: "distance", nearest: { x: 1, y: 2, cost: 1, usesMoveAction: false, path: [{ x: 1, y: 2, rotate: true }] } }).step, { x: 1, y: 2, w: 1, h: 2, note: "1" });
  assert.equal(marks({ code: "protected", positionRelated: false }).line, null);
  assert.deepEqual(marks({ code: "distance" }, { kind: "door", id: "gate" }).line.to, [5, 2.5]);
});

test("点了甲又点乙、关了资料：甲的回音到了也不说，不按甲的路线走", () => {
  const why = { figureId: "hero", action: "attack", target: { kind: "figure", id: "far" }, seq: 8, aiming: false };
  const at = { seq: 8, actor: "hero", attack: null, interact: null, selected: "far" };
  assert.ok(stillAsking(why, at));
  for (const now of [{ selected: "near" }, { selected: null }, { attack: "hero" }, { seq: 9 }, { actor: "ally" }]) assert.ok(!stillAsking(why, { ...at, ...now }));
  // 正在挑目标时点的，跟开着谁的资料无关。
  assert.ok(stillAsking({ ...why, aiming: true }, { ...at, attack: "hero", selected: "hero" }));
  assert.ok(!stillAsking({ ...why, aiming: true }, at));
  // 能力选目标：只认那一问，答了、问到下一个就不算。
  const ability = { ...why, action: "effect.activate", effectId: "e", choiceId: "first" };
  assert.ok(stillAsking(ability, { ...at, choice: "first" }));
  for (const choice of ["second", undefined]) assert.ok(!stillAsking(ability, { ...at, choice }));
  assert.ok(!stillAsking(why, { ...at, choice: "first" }));
});
