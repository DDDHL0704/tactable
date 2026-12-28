// 遭遇战标准开场的组军期（#1342）：谁能改、对方的阵容怎么算扣着、什么时候一起亮出来。写法同 cardRow.test.mjs。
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
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { armiesOpen, armyPoints, rosterStage, sealedArmy, standardOpening } = await vite.ssrLoadModule("/src/table/roster.ts");
const { awaitingMe } = await vite.ssrLoadModule("/src/table/awaiting.ts");
const { ArmyReveal } = await vite.ssrLoadModule("/src/table/ArmyReveal.tsx");
const { CardArea } = await vite.ssrLoadModule("/src/table/CardArea.tsx");

const unit = (id, nameZh, cost) => ({ id, name: id, nameZh, cost, health: 3, speed: 4 });
const units = new Map([unit("u-foot", "步兵", 6), unit("u-heavy", "重装兵", 9), unit("u-scout", "侦察兵", 3)].map((u) => [u.id, u]));
const cards = [
  { id: "c-armor", name: "armor", nameZh: "加厚护甲", cost: 2, deck: "upgrade", skirmishUpgrade: {} },
  { id: "c-order", name: "order", nameZh: "集火", cost: 1, deck: "command" },
];
const cardDefs = new Map(cards.map((c) => [c.id, c]));
const pkg = { units: [...units.values()], cards, conditions: [], effects: [] };
const group = (id, owner, unitDefId) => ({ id, owner, unitDefId, label: "", activated: false, figureIds: [] });
const zone = (owner, kind, list = []) => ({ id: `${owner}-${kind}`, owner, kind, name: kind, visibility: "owner", count: list.length, cards: list });
const card = (id, defId, faceUp) => ({ id, defId, faceUp, exhausted: false });
const seat = (label, playerId) => ({ label, playerId, nickname: null, connected: true });

const table = (more = {}) => ({
  roomId: "r1",
  mode: "skirmish",
  you: "p1",
  round: 1,
  seats: { p1: seat("红方", "a"), p2: seat("蓝方", "b") },
  groups: [],
  figures: [],
  tokens: [],
  trackers: [],
  log: [],
  zones: [zone("p1", "deck"), zone("p1", "hand"), zone("p1", "play"), zone("p1", "discard"), zone("p2", "deck"), zone("p2", "hand"), zone("p2", "play"), zone("p2", "discard")],
  ...more,
});
const p1Army = [group("g1", "p1", "u-foot"), group("g2", "p1", "u-foot")];
const p2Army = [group("g3", "p2", "u-heavy")];

test("没有就绪字段是自由桌面或已经开打，不算组军期", () => {
  assert.equal(rosterStage(table()), null);
  assert.equal(rosterStage(table({ skirmishReadySeats: null })), null);
});

test("自己没确认才能改；确认了、双方都确认过、旁观都只能看", () => {
  const stage = (skirmishReadySeats, you = "p1") => rosterStage(table({ skirmishReadySeats, you }));
  assert.equal(stage([]).editing, true);
  assert.equal(stage(["p2"]).editing, true);
  assert.equal(stage(["p1"]).editing, false);
  assert.equal(stage([], null).editing, false);
  assert.deepEqual([stage(["p1", "p2"]).editing, stage(["p1", "p2"]).opened], [false, true]);
});

test("对方坐着、服务器没发他的部署组：阵容扣着；自己的、空座位的、自由桌面的都不算", () => {
  const view = table({ skirmishReadySeats: [], groups: p1Army });
  assert.equal(sealedArmy(view, "p2"), true);
  assert.equal(sealedArmy(view, "p1"), false);
  assert.equal(sealedArmy({ ...view, seats: { ...view.seats, p2: seat("蓝方", null) } }, "p2"), false);
  assert.equal(sealedArmy(table({ groups: p1Army }), "p2"), false);
  // 旁观的两边都看不到。
  const watching = table({ you: null, skirmishReadySeats: ["p1"] });
  assert.deepEqual([sealedArmy(watching, "p1"), sealedArmy(watching, "p2")], [true, true]);
});

test("部署费用算上正面的升级牌，不算指令牌；战役只算部署组", () => {
  const zones = [zone("p1", "play", [card("x", "c-armor", true), card("y", "c-order", true)])];
  assert.equal(armyPoints(table({ groups: p1Army, zones }), "p1", units, cardDefs), 14);
  assert.equal(armyPoints(table({ groups: p1Army, zones, mode: "campaign" }), "p1", units, cardDefs), 12);
});

test("经历过组军期、刚公开的那份桌面才亮阵容", () => {
  const opened = table({ groups: [...p1Army, ...p2Army] });
  assert.equal(armiesOpen(opened, true), true);
  assert.equal(armiesOpen(opened, false), false, "自由桌面没有组军期");
  assert.equal(armiesOpen({ ...opened, skirmishReadySeats: ["p1", "p2"] }, true), false, "部署被撤销");
  assert.equal(armiesOpen({ ...opened, round: 2 }, true), false);
  assert.equal(armiesOpen({ ...opened, activation: { groupId: "g1", seat: "p1" } }, true), false);
  assert.equal(armiesOpen(table({ groups: p1Army }), true), false);
});

test("组军期的提醒：没确认等我组军，确认了不催；对方没入座时组好就不催", () => {
  assert.equal(awaitingMe(table({ skirmishReadySeats: [] })), "等你组军");
  assert.equal(awaitingMe(table({ skirmishReadySeats: ["p2"], groups: p1Army })), "等你组军");
  assert.equal(awaitingMe(table({ skirmishReadySeats: ["p1"], groups: p1Army })), null);
  const alone = { p1: seat("红方", "a"), p2: seat("蓝方", null) };
  assert.equal(awaitingMe(table({ skirmishReadySeats: [], groups: p1Army, seats: alone })), null);
  assert.equal(awaitingMe(table({ skirmishReadySeats: [], seats: alone })), "等你组军");
  assert.equal(awaitingMe(table({ skirmishReadySeats: ["p1", "p2"], groups: p1Army })), "等你开局");
  // 升级前开的旧房间没有就绪字段，照旧按服务器给的开场那一项提醒。
  const old = table({ groups: [...p1Army, ...p2Army], action: { available: [{ type: "skirmish.prepare", label: "按标准规则开场", enabled: true }] } });
  assert.equal(awaitingMe(old), "等你开局");
});

test("有任务牌堆，或者双方部署区都画了，才有标准开场可选", () => {
  const cells = [[0, 0]];
  const both = [
    { seat: "p1", name: "", cells },
    { seat: "p2", name: "", cells },
  ];
  assert.equal(standardOpening({ zones: both }), true);
  assert.equal(standardOpening({ skirmishMissionDecks: { red: ["s1"] } }), true);
  assert.equal(standardOpening({ zones: [both[0], { ...both[1], cells: [] }] }), false);
  assert.equal(standardOpening({ zones: [both[0]] }), false);
  assert.equal(standardOpening({}), false);
});

test("亮出来的阵容：两边都有，同名的合成一行，写合计费用和升级牌", () => {
  const view = table({ groups: [...p1Army, ...p2Army], zones: [zone("p1", "play", [card("x", "c-armor", true)]), zone("p2", "play")] });
  const html = renderToStaticMarkup(createElement(ArmyReveal, { view, pkg, units, onClose: () => {} }));
  const [red, blue] = html.split("reveal-side p2");
  assert.match(red, /红方/);
  assert.match(red, /步兵.*×2/);
  assert.match(red, />14<small>点/);
  assert.match(red, /加厚护甲/);
  assert.match(blue, /蓝方/);
  assert.match(blue, /重装兵/);
  assert.match(blue, />9<small>点/);
  assert.doesNotMatch(blue, /×/);
});

test("组军期自己的牌区只能看：牌库点不动，没有洗牌和弃牌堆", () => {
  const zones = [zone("p1", "deck", [card("0", null, false), card("1", null, false)]), zone("p1", "hand"), zone("p1", "play"), zone("p1", "discard")];
  const area = (more) => renderToStaticMarkup(createElement(CardArea, { view: table({ zones, ...more }), pkg, seat: "p1", run: async () => true }));
  const building = area({ skirmishReadySeats: [] });
  assert.match(building, /<button class="pile"[^>]*disabled/);
  assert.doesNotMatch(building, /洗牌库|弃牌堆|点一下抽一张/);
  assert.match(area({}), /洗牌库/);
});

test("战役里 0 张的牌堆不摆，补给那堆写明是补给；遭遇战抽空的牌库留着", () => {
  const supply = { id: "supply-deck", owner: null, kind: "deck", name: "补给牌", visibility: "none", count: 12, cards: [] };
  const area = (zones, mode) => renderToStaticMarkup(createElement(CardArea, { view: table({ zones, mode }), pkg, seat: "p2", run: async () => true }));
  const empty = [zone("p2", "deck"), zone("p2", "hand"), zone("p2", "play"), zone("p2", "discard")];
  const campaign = area([...empty, supply], "campaign");
  assert.equal(campaign.match(/class="pile[ "]/g).length, 1);
  assert.match(campaign.replace(/<[^>]+>/g, ""), /^补给 12/);
  assert.doesNotMatch(area([...empty, { ...supply, count: 0 }], "campaign"), /class="pile[ "]/);
  assert.match(area(empty, "skirmish"), /牌库还剩 0 张/);
});
