// 前后两份桌面差了什么、对方最后一步是哪一批、现在等不等我动。写法同 shopPrice.test.mjs。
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
const { diffMoments, lastFoeStep } = await vite.ssrLoadModule("/src/table/moments.ts");
const { awaitingMe } = await vite.ssrLoadModule("/src/table/awaiting.ts");
const { campaignWaits } = await vite.ssrLoadModule("/src/campaign/activeChoices.ts");

const figure = (extra) => ({ id: "f1", groupId: "g1", owner: "p1", x: 1, y: 1, w: 1, h: 1, damage: 0, flags: {}, conditions: [], defeated: false, ...extra });
const door = (open) => ({ id: "v:3,1", kind: "door", open });
const view = (extra) => ({
  seq: 1, round: 1, mode: "skirmish", you: "p2", map: { id: "m", edges: [door(false)] }, figures: [figure()], tokens: [], rolls: [], log: [], groups: [], trackers: [], ...extra,
});
const log = (seq, seat, text) => ({ seq, batchId: `b${seq}`, at: "2026-01-01T00:00:00Z", seat, text, undone: false });

test("挪位、掉血、开门、换轮各算一处变化", () => {
  const m = diffMoments(view(), view({ seq: 2, round: 2, figures: [figure({ x: 3, damage: 2 })], map: { id: "m", edges: [door(true)] } }), 0);
  assert.deepEqual(m.moved, [{ id: "f1", dx: -2, dy: 0 }]);
  // 数字冒在挨打时站的格子上。
  assert.deepEqual(m.hurt.map((h) => [h.text, h.x]), [["-2", 1]]);
  assert.deepEqual(m.doors.map((d) => d.edgeId), ["v:3,1"]);
  assert.equal(m.round, true);
});

test("同一步掷了骰子，掉血等骰子落定再冒", () => {
  const roll = { id: "r1", seq: 2, kind: "attack", dice: [{ dieId: "red", face: 0 }, { dieId: "red", face: 1 }] };
  const m = diffMoments(view(), view({ seq: 2, rolls: [roll], figures: [figure({ damage: 1 })] }), 0);
  assert.equal(m.roll, true);
  assert.ok(m.hurt[0].after >= 650);
});

test("聊天、重连后隔了几步、撤销，都不播", () => {
  assert.equal(diffMoments(view(), view(), 0), null);
  const hit = { figures: [figure({ damage: 2 })] };
  assert.equal(diffMoments(view(), view({ seq: 3, ...hit }), 0), null);
  assert.equal(diffMoments(view(), view({ seq: 2, ...hit, log: [log(2, "p1", "撤销第 1 步")] }), 0), null);
});

test("对方最后一步跳过只说激活的记录，自己动过手就没有", () => {
  const lines = [log(1, "p1", "突击兵 1 移动到 (2,3)"), log(2, "p1", "结束激活，突击兵")];
  assert.deepEqual(lastFoeStep(lines, "p2").summary, ["突击兵 1 移动到 (2,3)"]);
  assert.equal(lastFoeStep([...lines, log(3, "p2", "游击手 开始激活")], "p2"), null);
  assert.equal(lastFoeStep(lines, null), null);
});

test("对方撤销：说撤了哪一句，骰面不带", () => {
  const undone = { ...log(2, "p1", "突击兵 1 攻击 游击手 1，攻击骰 红 2、蓝 3"), undone: true };
  assert.deepEqual(lastFoeStep([log(1, "p2", "结束激活"), undone, log(3, "p1", "撤销第 2 步")], "p2").summary, ["撤销了：突击兵 1 攻击 游击手 1"]);
  // 太早的日志没带回来，就照原样写第几步。
  assert.deepEqual(lastFoeStep([log(3, "p1", "撤销第 2 步")], "p2").summary, ["撤销第 2 步"]);
});

test("等不等我动：别人的待选不算，轮到自己和自己的待选才算", () => {
  const action = (extra) => ({ phase: "activation", activeSeat: "p1", available: [], waitingFor: "p1", choice: null, ...extra });
  assert.equal(awaitingMe(view({ action: action() })), null);
  assert.equal(awaitingMe(view({ action: action({ activeSeat: "p2" }) })), "轮到你");
  assert.equal(awaitingMe(view({ action: action({ choice: { optionCount: 2 } }) })), null);
  assert.equal(awaitingMe(view({ action: action({ choice: { optionCount: 2, id: "c1", kind: "attack.target" } }) })), "等你选目标");
  assert.equal(awaitingMe(view({ you: null, action: action({ activeSeat: "p2" }) })), null);
});

test("战役页：整备分谁先谁后，自己整备完接着能开任务算同一件事", () => {
  const camp = (extra) => ({ name: "c", activeRoomId: null, story: { you: "p1", choice: null, waitingFor: null, next: ["m1"] }, preparation: null, ...extra });
  const prep = (p1, p2) => ({ setupComplete: true, sideDeck: null, status: { p1, p2 } });
  const keys = (c, prepares = true, choosing = false) => campaignWaits(c, prepares, choosing).map((w) => [w.key, w.text]);
  assert.deepEqual(keys(camp({ preparation: prep("inProgress", "waiting") })), [["next", "轮到你整备"]]);
  assert.deepEqual(keys(camp({ preparation: prep("waiting", "inProgress") })), []);
  assert.deepEqual(keys(camp({ preparation: { setupComplete: true, sideDeck: null, status: null } })), [["next", "可以开任务"]]);
  // 下一关归英雄方选，指挥官方只是等。
  assert.deepEqual(keys(camp({ story: { you: "p1", choice: null, next: ["m1", "m2"], choicesBy: "p2" } })), []);
  // 英雄方才挑支线，指挥官方这时只是等。
  const deck = { setupComplete: true, status: null, sideDeck: { needsChoice: true, built: false } };
  assert.deepEqual(keys(camp({ preparation: deck })), []);
  assert.deepEqual(keys(camp({ preparation: deck, story: { you: "p2", choice: null, waitingFor: null, next: ["m1"] } })), [["next", "等你挑支线"]]);
  assert.deepEqual(keys(camp({ activeRoomId: "r" }), true, true).map((k) => k[0]), ["choice", "room"]);
});
