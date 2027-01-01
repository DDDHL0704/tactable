// 牌从哪来、到哪去：换区并成几下、不拖慢别的、停在哪。写法同 play.test.mjs。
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
const { holdAt, passesOf } = await vite.ssrLoadModule("/src/table/passes.ts");
const { cuesOf } = await vite.ssrLoadModule("/src/table/play.ts");

const zone = (id, kind, owner) => ({ id, kind, owner, name: "", visibility: "all", count: 0, cards: [] });
const zones = [
  ...["p1", "p2"].flatMap((s) => ["deck", "hand", "play", "discard"].map((k) => zone(`${s}-${k}`, k, s))),
  zone("supply-deck", "deck", null),
];
const move = (fromZoneId, toZoneId, more = {}) => ({ kind: "cardMove", amount: 1, fromZoneId, toZoneId, ...more });
const line = (changes, more = {}) => ({ seq: 2, batchId: "b", at: "", seat: "p1", text: "", undone: false, changes: changes.map((c, i) => ({ order: i + 1, ...c })), ...more });
const prev = { action: null, seq: 1 };
const cues = (...lines) => cuesOf(lines, [], prev);
const passes = (me, ...changes) => passesOf(cues(line(changes)), zones, me);
const brief = (p) => `${p.from.seat ?? ""}${p.from.spot}>${p.to.seat ?? ""}${p.to.spot} ${p.cards.join("+") || `背${p.count}`}${p.read ? " 看" : ""} @${p.seat}`;

test("一次抽几张并成一叠：自己的看得见牌面，对方的只有张数", () => {
  const mine = [move("p1-deck", "p1-hand", { cardId: "a" }), move("p1-deck", "p1-hand", { cardId: "b" })];
  assert.deepEqual(passes("p1", ...mine).map(brief), ["p1deck>p1hand a+b @p1"]);
  assert.deepEqual(passes("p2", move("p1-deck", "p1-hand", { amount: 2 })).map(brief), ["p1deck>p1hand 背2 @p1"]);
});

test("打出去又弃掉的接成一路，不露两次面；一次打两张也一样", () => {
  const hurt = { kind: "damage", figureId: "f1", amount: 1 };
  assert.deepEqual(passes("p2", move("p1-hand", "p1-play", { cardId: "a" }), hurt, move("p1-play", "p1-discard", { cardId: "a" })).map(brief), ["p1hand>p1discard a 看 @p1"]);
  const two = ["a", "b"].map((cardId) => move("p1-hand", "p1-play", { cardId })), gone = ["a", "b"].map((cardId) => move("p1-play", "p1-discard", { cardId }));
  assert.deepEqual(passes("p1", ...two, ...gone).map(brief), ["p1hand>p1discard a+b @p1"]);
});

test("抽两张、打掉其中一张：只有打掉的那张进弃牌堆", () => {
  const draw = ["a", "b"].map((cardId) => move("p1-deck", "p1-hand", { cardId }));
  assert.deepEqual(passes("p1", ...draw, move("p1-hand", "p1-play", { cardId: "a" }), move("p1-play", "p1-discard", { cardId: "a" })).map(brief), ["p1deck>p1discard a @p1", "p1deck>p1hand b @p1"]);
});

test("同一刻抽的，中间夹着打牌也并成一叠", () => {
  const draw = (cardId) => move("p1-deck", "p1-hand", { cardId });
  assert.deepEqual(passes("p1", draw("a"), move("p1-hand", "p1-discard", { cardId: "b" }), draw("c")).map(brief), ["p1deck>p1hand a+c @p1", "p1hand>p1discard b @p1"]);
});

test("交给对方的在收牌那一边露面；看不到去向的原样留着，不猜", () => {
  assert.deepEqual(passes("p1", move("p2-hand", "p1-hand", { cardId: "a" }), move("p1-hand", "owned", { amount: 3 }), move("p1-play", "removed", { cardId: "b" })).map(brief), [
    "p2hand>p1hand a @p1",
    "p1hand>owned 背3 @p1",
    "p1play>removed b @p1",
  ]);
  assert.deepEqual(passes("p2", move("supply-deck", "p2-play", { cardId: "s" })).map((p) => [p.from.seat, p.seat]), [[null, "p2"]]);
});

test("洗牌只演牌堆；翻面和原地没动的不演；亮牌按写明的去向收", () => {
  const [shuffle, ...rest] = passes("p1", move("p1-deck", "p1-deck", { event: "shuffle", amount: undefined }), move("p1-play", "p1-play", { event: "flipUp", cardId: "a" }), move("p1-hand", "p1-hand", { cardId: "a" }));
  assert.deepEqual([shuffle.shuffle, shuffle.count, rest.length], [true, 1, 0]);
  const show = (destination) => brief(passes("p1", { kind: "reveal", cardId: "a", fromZoneId: "p2-deck", ...(destination ? { destination } : {}) })[0]);
  assert.deepEqual([show("bottom"), show("discard"), show("hand"), show()], ["p2deck>p2deck a 看 @p2", "p2deck>p2discard a 看 @p2", "p2deck>p2hand a 看 @p2", "p2deck>p2owned a 看 @p2"]);
});

test("牌不占时间：夹在伤害中间、走到半路都不把别的拆开", () => {
  const hit = (figureId, more) => ({ kind: "damage", figureId, amount: 1, ...more });
  const plain = (list) => list.filter((c) => c.kind !== "cards").map((c) => [c.kind, c.at, c.ms, c.changes?.length ?? 0]);
  assert.deepEqual(plain(cues(line([hit("f1"), move("p1-hand", "p1-discard"), hit("f2")]))), plain(cues(line([hit("f1"), hit("f2")]))));
  const walk = line([], { order: 1, movement: { figureId: "f1", mode: "move", path: [0, 1, 2, 3].map((x) => ({ x, y: 0, w: 1, h: 1 })), cost: 3, difficultExtra: 0, enemyExtra: 0 } });
  const trap = (...changes) => line(changes.map((c, i) => ({ ...c, order: i + 2 })), { text: "陷阱" });
  const all = cues(walk, trap(move("p1-deck", "p1-hand"), hit("f1", { pathIndex: 2 })));
  assert.deepEqual(plain(all), plain(cues(walk, trap(hit("f1", { pathIndex: 2 })))));
  assert.equal(all.filter((c) => c.kind === "cards").length, 1);
});

test("停在队伍那一栏靠里的一侧，和“牌”对齐；手机上队伍占满一行就上下放，都不出屏", () => {
  const size = { w: 128, h: 190 }, wide = { w: 1280, h: 800 }, phone = { w: 390, h: 844 };
  const box = (left, top, right, bottom) => ({ left, top, right, bottom });
  assert.deepEqual(holdAt(box(12, 400, 230, 620), box(180, 400, 224, 432), size, wide, 0), { x: 242, y: 321 });
  assert.deepEqual(holdAt(box(1040, 90, 1268, 300), box(1210, 90, 1260, 122), size, wide, 0), { x: 900, y: 12 });
  const low = holdAt(box(0, 600, 390, 690), box(320, 600, 380, 644), size, phone, 0);
  assert.deepEqual(low, { x: 250, y: 398 });
  // 三叠并排放得下，不压在一处，也不出屏。
  for (const right of [171, 380]) {
    const xs = [0, 1, 2].map((slot) => holdAt(box(0, 600, 390, 690), box(right - 50, 600, right, 644), { w: 96, h: 134 }, phone, slot).x).sort((a, b) => a - b);
    assert.ok(xs[0] >= 12 && xs[2] + 96 <= 378 && xs[1] - xs[0] >= 96 && xs[2] - xs[1] >= 96, String(xs));
  }
});
