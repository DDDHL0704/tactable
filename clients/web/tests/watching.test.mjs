// 正在看哪一段演出：盖着几层时报最上面那层，攻击报是这一组本轮第几次；写给对方看的那句。写法同 headline.test.mjs。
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
const { watchingNow, watchingText } = await vite.ssrLoadModule("/src/table/watching.ts");

const shot = (id, seq, attackerFigureId) => ({ id, seq, kind: "attack", automatic: true, attackerFigureId });
const rolls = [shot("old", 2, "a"), shot("r1", 5, "a"), shot("r2", 6, "x"), shot("r3", 8, "b")];
const view = {
  groups: [{ figureIds: ["a", "b"] }, { figureIds: ["x"] }],
  rolls,
  log: [
    { seq: 1, text: "" }, { seq: 2, rollId: "old", text: "" }, { seq: 3, kind: "round.start", text: "" },
    { seq: 5, rollId: "r1", batchId: "batch-1", text: "" }, { seq: 6, rollId: "r2", batchId: "batch-2", text: "" }, { seq: 8, rollId: "r3", batchId: "batch-3", text: "" },
  ],
};
const none = { story: null, brief: false, roll: null, recap: false, step: null };
const told = (more, objectives = []) => ({ fresh: [{ id: "e", seq: 8, title: { text: "门开了" }, text: { text: "里面有人。" }, actions: [], ...more }], objectives });

test("攻击报这一组本轮第几次，上一轮的、别的组的不算", () => {
  assert.deepEqual(watchingNow(view, { ...none, roll: rolls[3] }), { kind: "attack", batchId: "batch-3", index: 2 });
  assert.equal(watchingNow(view, { ...none, roll: rolls[2] }).index, 1);
});

test("最后一枪打完同一步换了轮，还是这一轮的第二枪；同一步掷的两枪分得清", () => {
  const index = (log, roll, more = {}) => watchingNow({ ...view, ...more, log }, { ...none, roll }).index;
  const turned = [...view.log.slice(0, 5), view.log[5], { seq: 8, kind: "round.start", text: "" }];
  assert.equal(index(turned, rolls[3]), 2);
  // 撤掉的换轮不算换过。
  assert.equal(index([...view.log.slice(0, 5), { seq: 7, kind: "round.start", text: "", undone: true }, view.log[5]], rolls[3]), 2);
  const pair = [shot("m", 9, "a"), shot("n", 9, "b")];
  const both = [...view.log.slice(0, 3), { seq: 9, rollId: "m", batchId: "both", text: "" }, { seq: 9, rollId: "n", batchId: "both", text: "" }];
  assert.deepEqual(pair.map((r) => index(both, r, { rolls: pair })), [1, 2]);
});

test("前面打过几次说不准时只说在看攻击", () => {
  const index = (log) => watchingNow({ ...view, log }, { ...none, roll: rolls[3] }).index;
  // 战报头上截掉了；早先一枪的骰卡已经不在。
  assert.equal(index(view.log.slice(3)), undefined);
  assert.equal(index([...view.log.slice(0, 3), { seq: 4, kind: "attack.result", text: "" }, view.log[5]]), undefined);
});

test("战报里说不出是哪一批就不报；检定等结果写了再报", () => {
  const roll = (r, log) => watchingNow({ ...view, log }, { ...none, roll: r });
  assert.equal(roll(rolls[3], view.log.slice(0, 5)), null);
  assert.equal(roll(rolls[3], [{ seq: 8, rollId: "r3", text: "" }]), null);
  const check = { id: "c", seq: 9, kind: "test", automatic: true, test: {} };
  const thrown = { seq: 9, rollId: "c", batchId: "batch-c", text: "掷骰" };
  assert.equal(roll(check, [thrown]), null);
  assert.deepEqual(roll(check, [thrown, { ...thrown, kind: "check.result" }]), { kind: "check", batchId: "batch-c", index: undefined });
});

test("盖着几层时报最上面那层；都没有就是看完了", () => {
  const step = { lines: [{ batchId: "m", movement: { mode: "move" } }] };
  assert.equal(watchingNow(view, { story: told(), brief: true, roll: rolls[3], recap: true, step }).kind, "attack");
  assert.deepEqual(watchingNow(view, { ...none, story: told(), step }), { kind: "story", batchId: "batch-3", index: undefined });
  assert.deepEqual(watchingNow(view, { ...none, brief: true, step }), { kind: "briefing" });
  assert.deepEqual(watchingNow(view, { ...none, step }), { kind: "move", batchId: "m", index: undefined });
  assert.equal(watchingNow(view, { ...none, step: { lines: [{ batchId: "m" }] } }), null);
  assert.equal(watchingNow(view, none), null);
});

test("念的剧情里有一条只给本席看，就什么都不报", () => {
  const step = { lines: [{ batchId: "m", movement: { mode: "move" } }] };
  const now = (story) => watchingNow(view, { ...none, story, step });
  assert.equal(now(told({ onlySeat: "p2" })), null);
  // 没有正文、只有英雄方看得到的也是情报。
  assert.equal(now(told({ onlySeat: "p2", text: null })), null);
  const [open] = told().fresh;
  assert.equal(now({ fresh: [open, { ...open, id: "s", onlySeat: "p1" }], objectives: [] }), null);
  // 指挥官方的记账步骤不是在念的内容，照报。
  assert.equal(now({ fresh: [{ ...open, id: "s", onlySeat: "p1", text: null }, open], objectives: [] }).kind, "story");
  // 新目标只给指挥官方看的不报；写明公开的、英雄方的，两席都看得到。
  const goal = { id: "o", text: "守住终端" };
  assert.equal(now(told({}, [{ ...goal, seat: "p1" }])), null);
  assert.equal(now(told({}, [{ ...goal, seat: "p1", audience: "all" }, { ...goal, seat: "p2" }])).kind, "story");
});

test("写给对方看的那句", () => {
  assert.equal(watchingText({ kind: "attack", index: 2 }), "对方在看第 2 次攻击");
  assert.equal(watchingText({ kind: "attack" }), "对方在看攻击");
  assert.equal(watchingText({ kind: "round" }), "对方在看换轮");
  assert.equal(watchingText({ kind: "briefing" }), "对方在看任务简报");
});
