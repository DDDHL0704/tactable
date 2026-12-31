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
  log: [{ seq: 3, kind: "round.start", text: "" }, { seq: 8, rollId: "r3", batchId: "batch-3", text: "" }],
};
const none = { story: false, roll: null, recap: false, step: null };

test("攻击报这一组本轮第几次，上一轮的、别的组的不算", () => {
  assert.deepEqual(watchingNow(view, { ...none, roll: rolls[3] }), { kind: "attack", batchId: "batch-3", index: 2 });
  assert.equal(watchingNow(view, { ...none, roll: rolls[2] }).index, 1);
});

test("盖着几层时报最上面那层；都没有就是看完了", () => {
  const step = { lines: [{ batchId: "m", movement: { mode: "move" } }] };
  assert.equal(watchingNow(view, { story: true, roll: rolls[3], recap: true, step }).kind, "attack");
  assert.equal(watchingNow(view, { ...none, story: true, step }).kind, "story");
  assert.deepEqual(watchingNow(view, { ...none, step }), { kind: "move", batchId: "m" });
  assert.equal(watchingNow(view, { ...none, step: { lines: [{ batchId: "m" }] } }), null);
  assert.equal(watchingNow(view, none), null);
});

test("写给对方看的那句", () => {
  assert.equal(watchingText({ kind: "attack", index: 2 }), "对方在看第 2 次攻击");
  assert.equal(watchingText({ kind: "attack" }), "对方在看攻击");
  assert.equal(watchingText({ kind: "round" }), "对方在看换轮");
});
