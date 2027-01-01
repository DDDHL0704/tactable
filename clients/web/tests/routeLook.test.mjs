// 走之前看清的那条路：线、每步花费、沿途短牌，可能的只说可能。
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
const { flagText, placeFlag, routeLook, worthLook } = await vite.ssrLoadModule("/src/table/routeLook.ts");

const step = (x, y, more = {}) => ({ x, y, rotate: false, cost: 1, difficultExtra: 0, enemyExtra: 0, events: [], skipped: false, ...more });
const me = { id: "me", x: 0, y: 0, w: 1, h: 1 };
const name = (id) => (id === "foe" ? "突击兵" : undefined);

test("平常的路点一下就走，有多花的、会触发什么的才先看", () => {
  assert.equal(worthLook([step(1, 0), step(2, 0)]), false);
  assert.equal(worthLook([step(1, 0, { cost: 2, difficultExtra: 1 })]), true);
  assert.equal(worthLook([step(1, 0, { cost: 2, enemyExtra: 1 })]), true);
  assert.equal(worthLook([step(1, 0, { events: [{ at: { x: 1, y: 0 }, kind: "reaction", possible: true }] })]), true);
});

test("花费写在走到的那一格左边，多花的说明为什么", () => {
  const look = routeLook(me, [step(1, 0), step(2, 0, { cost: 3, difficultExtra: 1, enemyExtra: 1 })], name);
  assert.deepEqual(look.line, [[0.5, 0.5], [1.5, 0.5], [2.5, 0.5]]);
  assert.deepEqual(look.costs, [{ x: 1, y: 0.5, cost: 1 }, { x: 2, y: 0.5, cost: 3, why: "困难 敌方" }]);
  assert.deepEqual(look.rest, []);
});

test("一定会停下的，后面那截另画，不写花费", () => {
  const stop = { at: { x: 1, y: 0 }, kind: "stop", possible: false };
  const look = routeLook(me, [step(1, 0, { events: [stop] }), step(2, 0, { cost: 0, skipped: true })], name);
  assert.deepEqual(look.line, [[0.5, 0.5], [1.5, 0.5]]);
  assert.deepEqual(look.rest, [[1.5, 0.5], [2.5, 0.5]]);
  assert.equal(look.costs.length, 1);
  assert.deepEqual(look.flags, [{ x: 1.5, y: 0.5, text: "停在这里", sure: true, sides: ["up", "down"] }]);
});

test("占两格的转了向，线从转过来的底座中间走", () => {
  assert.deepEqual(routeLook({ ...me, w: 2 }, [step(0, 0, { rotate: true }), step(0, 1)], name).line, [[1, 0.5], [0.5, 1], [0.5, 2]]);
});

test("只说可能的都带可能，一定会的直接说", () => {
  const e = (more) => ({ at: { x: 1, y: 0 }, possible: true, ...more });
  assert.equal(flagText(e({ kind: "reaction", sourceLabel: "守望" })), "可能触发「守望」");
  assert.equal(flagText(e({ kind: "reaction" })), "可能触发");
  assert.equal(flagText(e({ kind: "damage", amount: 2 })), "可能受 2 伤害");
  assert.equal(flagText(e({ kind: "damage" })), "可能受伤");
  assert.equal(flagText(e({ kind: "damage", outcome: "wounded" })), "可能负伤");
  assert.equal(flagText(e({ kind: "damage", possible: false, amount: 2, outcome: "defeated" })), "受 2 伤害，倒下");
  assert.equal(flagText(e({ kind: "stop" })), "可能停在这里");
  assert.equal(flagText(e({ kind: "push", possible: false, count: 2 })), "推开 2 个，不能再走");
  assert.equal(flagText(e({ kind: "damage", possible: false, amount: 1 }), "突击兵"), "突击兵 受 1 伤害");
});

test("同一格几件事并成一块牌，挂在不挡路的那边；倒下了不再说停", () => {
  const at = { x: 1, y: 0 };
  const events = [
    { at, kind: "damage", possible: false, amount: 3, targetId: "me", outcome: "defeated" },
    { at, kind: "stop", possible: false },
    { at, kind: "damage", possible: true, amount: 1, targetId: "foe" },
  ];
  const [flag] = routeLook(me, [step(1, 0, { events }), step(1, -1, { skipped: true })], name).flags;
  assert.equal(flag.text, "受 3 伤害，倒下，突击兵 可能受 1 伤害");
  assert.equal(flag.sides[0], "right");
});

test("同一格上好几份伤害加起来写，同名的响应写几份", () => {
  const e = (more) => ({ at: { x: 1, y: 0 }, possible: false, ...more });
  const flag = (...events) => routeLook(me, [step(1, 0, { events })], name).flags[0].text;
  const hit = e({ kind: "damage", amount: 2, targetId: "me" });
  assert.equal(flag(hit, hit, hit), "受 6 伤害");
  assert.equal(flag(hit, { ...hit, outcome: "defeated" }, e({ kind: "stop" })), "受 4 伤害，倒下");
  assert.equal(flag(hit, { ...hit, targetId: "foe" }), "受 2 伤害，突击兵 受 2 伤害");
  const bell = (sourceId) => e({ kind: "reaction", sourceId, sourceLabel: "警铃", possible: true });
  assert.equal(flag(bell("a"), bell("a")), "可能触发「警铃」");
  assert.equal(flag(bell("a"), bell("a"), bell("b"), bell("b")), "可能触发「警铃」 ×2");
});

test("短牌挑盖住东西最少的一边，左右不出图", () => {
  const flag = { x: 2.5, y: 2.5, text: "", sure: true, sides: ["up", "right", "down"] };
  const put = (cells, more = {}) => placeFlag({ ...flag, ...more }, 2, 0.4, cells.map(([x, y, n = 1]) => ({ x: x + 0.1, y: y + 0.1, w: 0.8, h: 0.8, n })), { x: 0, w: 10 });
  const side = (at) => (at.y < 2 ? "up" : at.y > 3 ? "down" : "right");
  assert.equal(side(put([])), "up");
  assert.equal(side(put([[2, 1]])), "right");
  assert.equal(side(put([[2, 1], [3, 2]])), "down");
  assert.equal(side(put([[2, 1], [3, 2, 3], [2, 3, 3]])), "up");
  // 靠着左沿：上下摆的往里挪，左边摆不下的不挑。
  assert.equal(put([], { x: 0.5 }).x, 1);
  assert.equal(side(put([[0, 1]], { x: 0.5, sides: ["left", "up"] })), "up");
});
