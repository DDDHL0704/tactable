// 门现在怎么开：互动开门、收回放置的门是正常入口，哪种房间都在；点了就开只有自由桌面有。写法同 cardRow.test.mjs。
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
const { doorOpening, turnedUp } = await vite.ssrLoadModule("/src/table/objects.ts");

const door = (more = {}) => ({ id: "d1", grouped: false, edgeIds: ["d1"], name: null, open: false, locked: false, openSeats: null, shut: false, health: null, damage: 0, incapacitated: false, cx: 0, cy: 0, ...more });
const near = { id: "f1", canOpen: true, reason: null };
const far = { id: "f1", canOpen: false, reason: null };
const ways = (d, how) => doorOpening(d, { actor: null, reclaim: false, free: false, ...how }, (s) => (s === "p1" ? "指挥官方" : "英雄方"));

test("行动中的棋子能互动开门，和是不是自由桌面无关", () => {
  for (const free of [true, false]) {
    const w = ways(door(), { actor: near, free });
    assert.equal(w.by, "interact");
    assert.equal(w.reason, null);
  }
  // 剧情检定的门锁着、限定了阵营，服务器列进了互动目标就照样能点。
  assert.equal(ways(door({ locked: true, shut: true }), { actor: near }).by, "interact");
  assert.equal(ways(door({ openSeats: ["p2"] }), { actor: near }).by, "interact");
});

test("收回放置的门照旧能点", () => {
  assert.equal(ways(door(), { reclaim: true }).by, "reclaim");
  assert.equal(ways(door(), { reclaim: true, actor: far }).by, "reclaim");
});

test("点了就开只有自由桌面有，别的房间说清要用互动", () => {
  assert.equal(ways(door(), { free: true }).by, "toggle");
  const w = ways(door(), {});
  assert.equal(w.by, null);
  assert.equal(w.reason, "轮到本方棋子行动时，用它互动开门");
  assert.equal(ways(door(), { actor: far }).reason, "当前棋子不在这扇门旁边");
  assert.equal(ways(door(), { actor: { ...far, reason: "行动用完了" } }).reason, "行动用完了");
});

test("手动修正能打开普通的门；锁着的、限定了阵营的服务器不收，不给", () => {
  assert.equal(ways(door(), {}).force, true);
  assert.equal(ways(door(), { actor: far }).force, true);
  assert.equal(ways(door({ locked: true, shut: true }), {}).force, false);
  const w = ways(door({ openSeats: ["p2"], shut: true }), {});
  assert.equal(w.force, false);
  assert.equal(w.reason, "只有英雄方能开");
});

test("只有从背面翻过来的标记算翻开，新摆上来的不算", () => {
  const t = (id, faceUp) => ({ id, faceUp });
  assert.deepEqual(turnedUp([t("a", false), t("b", true), t("c", false)], [t("a", true), t("b", true), t("c", false), t("d", true)]), ["a"]);
});
