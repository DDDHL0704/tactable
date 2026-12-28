// 对方这次激活留在地图上的痕迹：路接着画，攻击线只画这次激活里见过的那一次。写法同 moments.test.mjs。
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
const { followFoe, trailOf } = await vite.ssrLoadModule("/src/table/foeTrail.ts");
const { diffMoments, lastFoeStep } = await vite.ssrLoadModule("/src/table/moments.ts");

const unit = (id, groupId, owner, x, y) => ({ id, groupId, owner, unitDefId: "u", label: "1", x, y, w: 1, h: 1, damage: 0, strain: 0, flags: {}, conditions: [], defeated: false });
/** 我坐英雄方，对方两组各一枚，正在激活第一组。 */
const first = {
  seq: 1, round: 1, mode: "campaign", you: "p2", map: { id: "m", edges: [] }, tokens: [], rolls: [], groups: [], trackers: [], zones: [],
  figures: [unit("a1", "ga", "p1", 1, 1), unit("b1", "gb", "p1", 1, 5), unit("h1", "gh", "p2", 6, 1)],
  action: { phase: "activation", activeSeat: "p1", activationId: "act1" },
  log: [{ seq: 1, batchId: "b1", at: "2026-01-01T00:00:00Z", seat: "p2", text: "结束激活，英雄", undone: false }],
};
const next = (v, seat, text, change = {}) => ({ ...v, seq: v.seq + 1, log: [...v.log, { seq: v.seq + 1, batchId: `b${v.seq + 1}`, at: "2026-01-01T00:00:00Z", seat, text, undone: false }], ...change });
const walk = (v, id, x, y, more = {}) => next(v, "p1", `${id} 移动`, { figures: v.figures.map((f) => (f.id === id ? { ...f, x, y } : f)), ...more });
const shoot = (v, id) => next(v, "p1", `${id} 攻击 h1`, { rolls: [...v.rolls, { id: `r${v.seq + 1}`, seq: v.seq + 1, seat: "p1", kind: "attack", dice: [{ dieId: "d", face: 0, pool: "attack" }], applied: true, attackerFigureId: id, targetFigureId: "h1" }] });
const undo = (v, back) => ({ ...back, seq: v.seq + 1, log: next(v, "p1", `红方 撤销第 ${v.seq} 步`).log });
const mine = (v) => next(v, "p2", "h1 移动", { figures: v.figures.map((f) => (f.id === "h1" ? { ...f, y: f.y + 1 } : f)) });
const act = (activationId) => ({ action: { ...first.action, activationId } });

/** 一份份放过去，每一份画出什么：路是起点到终点，攻击是从哪打到哪。 */
function play(...views) {
  let [prev, trail] = [null, null];
  return views.map((v, i) => {
    trail = followFoe(trail, v, lastFoeStep(v.log, v.you), prev && diffMoments(prev, v, 1000 * i));
    prev = v;
    const seen = trailOf(trail, []);
    return seen && { moves: seen.moves.map((m) => [...m.from, ...m.to]), shot: seen.shot && [...seen.shot.from, ...seen.shot.to] };
  });
}

test("同一次激活里先打再走：路和攻击线都在，攻击线跟着攻击者现在站的地方", () => {
  const s1 = walk(first, "a1", 2, 1), s2 = shoot(s1, "a1"), s3 = walk(s2, "a1", 2, 3);
  const seen = play(first, s1, s2, s3);
  assert.deepEqual(seen[1], { moves: [[1.5, 1.5, 2.5, 1.5]], shot: null });
  assert.deepEqual(seen[2].shot, [2.5, 1.5, 6.5, 1.5]);
  assert.deepEqual(seen[3], { moves: [[1.5, 1.5, 2.5, 3.5]], shot: [2.5, 3.5, 6.5, 1.5] });
});

test("上一轮打过、骰卡还在桌上：这一轮只走路，不再画那次攻击", () => {
  const shot = shoot(first, "a1");
  // 中间我自己动过手。
  const answered = mine(shot);
  assert.deepEqual(play(first, shot, answered, walk(answered, "a1", 2, 1, { round: 2, ...act("act2") })).slice(2), [null, { moves: [[1.5, 1.5, 2.5, 1.5]], shot: null }]);
  // 我没动手，直接换了轮。
  assert.equal(play(first, shot, walk(shot, "a1", 2, 1, { round: 2, ...act("act2") }))[2].shot, null);
  // 同一轮里又激活了一次。
  assert.equal(play(first, shot, walk(shot, "a1", 2, 1, act("act2")))[2].shot, null);
});

test("换了一组、换了图，前面的都不留", () => {
  const shot = shoot(walk(first, "a1", 2, 1), "a1");
  assert.deepEqual(play(first, walk(first, "a1", 2, 1), shot, walk(shot, "b1", 2, 5))[3], { moves: [[1.5, 5.5, 2.5, 5.5]], shot: null });
  assert.equal(play(first, shot, walk(shot, "a1", 2, 2, { map: { id: "m2", edges: [] } }))[2], null);
});

test("撤销：攻击线拿掉，路退回到现在站的地方；接着打的照画", () => {
  const s1 = walk(first, "a1", 2, 1), s2 = shoot(s1, "a1"), s3 = undo(s2, s1), s4 = shoot(s3, "a1");
  const seen = play(first, s1, s2, s3, s4);
  assert.deepEqual(seen[3], { moves: [[1.5, 1.5, 2.5, 1.5]], shot: null });
  assert.deepEqual(seen[4].shot, [2.5, 1.5, 6.5, 1.5]);
  // 退回来的是更早一次攻击的骰卡，也不画。
  const older = shoot(first, "a1"), again = shoot(older, "a1");
  assert.equal(play(first, older, again, undo(again, older))[3], null);
});

test("刷新后只剩最后一步的攻击；自己动过手、旁观都没有", () => {
  const shot = shoot(first, "a1");
  assert.deepEqual(play(shot)[0], { moves: [], shot: [1.5, 1.5, 6.5, 1.5] });
  assert.equal(play(walk(shot, "a1", 2, 1))[0], null);
  assert.equal(play(mine(shot))[0], null);
  assert.equal(play({ ...shot, you: null })[0], null);
});
