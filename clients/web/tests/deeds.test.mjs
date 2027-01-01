// 能完成目标的互动：底座上那个键写什么、常驻目标写还差什么、什么时候先问一句。跑法：cd clients/web && npm test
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
const { goalDeed, goalLines, litDeeds, losesWin, winLine } = await vite.ssrLoadModule("/src/table/deeds.ts");
const { goalView } = await vite.ssrLoadModule("/src/table/missionFixture.ts");
const seat = (s) => (s === "p1" ? "守军" : "小队");
const who = () => "斥候";

test("现在能做的：键上直接写要做的事，费用分开写", () => {
  const near = goalDeed(goalView("p2", "near"));
  assert.deepEqual([near.label, near.cost, near.wins, near.spends, near.targets.map((t) => t.id)], ["登上运输艇", null, false, true, ["ship"]]);
  const v = goalView("p2", "win");
  v.action.objectiveInteractions[0].label = "撤离（1 移动点）";
  const paid = goalDeed(v);
  assert.deepEqual([paid.label, paid.cost, paid.wins, paid.spends], ["撤离", "1 移动点", true, false]);
  // 没起名的只写了对象，补成一句做的事。
  v.action.objectiveInteractions[0].label = "互动：终端";
  assert.equal(goalDeed(v).label, "和终端互动");
  assert.equal(goalDeed(goalView("p2", "far")), null);
});

test("对方那一席没有键，但做了就赢的写出来、地图上也亮", () => {
  const foe = goalView("p1", "win");
  assert.equal(goalDeed(foe), null);
  assert.equal(winLine(foe), "登上运输艇就能赢");
  assert.deepEqual(litDeeds(foe).map((d) => d.wins), [true]);
  // 不是一步就赢的，对方那边不亮。
  assert.deepEqual(litDeeds(goalView("p1", "near")), []);
  assert.equal(winLine(goalView("p1", "near")), null);
});

test("好几处能做时，有能赢的只说能赢的；名字不一样就写“完成目标”", () => {
  const v = goalView("p2", "near");
  const [row] = v.action.objectiveInteractions;
  v.action.objectiveInteractions.push({ ...row, label: "打开闸门", target: { kind: "door", id: "gate" } });
  v.action.available.find((o) => o.type === "interact").objectiveTargetIds.push("gate");
  assert.deepEqual([goalDeed(v).label, goalDeed(v).targets.length], ["完成目标", 2]);
  const o = v.action.available.find((x) => x.type === "interact");
  Object.assign(o, { wins: true, winningTargetIds: ["gate"] });
  v.action.objectiveInteractions[1].wins = true;
  assert.deepEqual([goalDeed(v).label, goalDeed(v).targets.map((t) => t.id)], ["打开闸门", ["gate"]]);
});

test("还差什么：人数、距离都写出数，满足了就没有", () => {
  // 人数写在目标那一行上了，这里只说别的；服务器没给计数时照旧写全。
  const bare = goalView("p2", "far");
  assert.deepEqual(goalLines(bare, seat, who)[0].lacks, ["还差 4 格"]);
  delete bare.story.objectives[0].counts;
  const [far] = goalLines(bare, seat, who);
  assert.deepEqual([far.label, far.ready, far.lacks], ["登上运输艇", false, ["机库：守军 3 名，最多 2 名", "还差 4 格"]]);
  const [win] = goalLines(goalView("p1", "win"), seat, who);
  assert.deepEqual([win.ready, win.wins, win.lacks], [true, true, []]);
  // 同一个目标几处都行时只写最近的那处。
  const v = goalView("p2", "far");
  const [row] = v.action.objectiveInteractions;
  v.action.objectiveInteractions.push({ ...row, distance: 3, target: { kind: "token", id: "b" }, shortfalls: [{ kind: "distance", current: 3, limit: 1, missing: 2 }] });
  assert.deepEqual(goalLines(v, seat, who).map((l) => l.lacks), [["还差 2 格"]]);
  const say = (s) => goalLines({ action: { figureId: null, objectiveInteractions: [{ ...row, shortfalls: [s] }] } }, seat, who)[0].lacks;
  assert.deepEqual(say({ kind: "nearby", current: 2, limit: 3, seat: "p1" }), ["3 格内还有守军 2 名"]);
  assert.deepEqual(say({ kind: "count", current: 1, limit: 3, missing: 2, regionLabel: "出口" }), ["出口还差 2 名"]);
  assert.deepEqual(say({ kind: "activate" }), ["要等斥候行动"]);
  assert.deepEqual(say({ kind: "waiting" }), []);
  assert.deepEqual(say({ kind: "unreachable" }), ["现在没有路能过去"]);
  // 走都没走到，先不提行动；别的都齐了才说。
  const late = (...shortfalls) => goalLines({ action: { figureId: null, objectiveInteractions: [{ ...row, shortfalls }] } }, seat, who)[0].lacks;
  assert.deepEqual(late({ kind: "action", missing: 1 }, { kind: "distance", missing: 4 }), ["还差 4 格"]);
  assert.deepEqual(late({ kind: "action", missing: 1 }), ["要 1 个行动"]);
});

test("能赢时把最后一个行动花在别处、就此结束才问；还剩两个行动、或者那件事不占行动就不问", () => {
  const v = goalView("p2", "win");
  const deed = goalDeed(v);
  for (const op of [{ type: "action.move" }, { type: "attack.declare" }, { type: "figure.rest" }, { type: "interact", target: { kind: "token", id: "box" } }]) assert.equal(losesWin(v, deed, op, false), true, op.type);
  assert.equal(losesWin(v, deed, { type: "activation.end" }, true), true);
  assert.equal(losesWin(v, deed, { type: "interact", target: { kind: "token", id: "ship" } }, false), false);
  assert.equal(losesWin(v, deed, { type: "figure.move" }, false), false);
  const two = { ...v, action: { ...v.action, actionsLeft: 2 } };
  assert.equal(losesWin(two, deed, { type: "action.move" }, false), false);
  assert.equal(losesWin(v, { ...deed, spends: false }, { type: "action.move" }, false), false);
  assert.equal(losesWin(v, goalDeed(goalView("p2", "near")), { type: "activation.end" }, true), false);
});
