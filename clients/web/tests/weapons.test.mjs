// 改装装在哪件武器上：按持有编号配对，两把同名武器也分得清。写法同 shopPrice.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createElement as h } from "react";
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
const { heldWeapons, surgeSets, weaponInUse, weaponLabel, weaponOf } = await vite.ssrLoadModule("/src/table/weapons.ts");
const { figureFace } = await vite.ssrLoadModule("/src/table/activation.ts");
const { surgeText } = await vite.ssrLoadModule("/src/table/labels.ts");
const { UnitAbilities, UnitStats } = await vite.ssrLoadModule("/src/table/UnitStats.tsx");

const cards = [
  { id: "rifle", name: "Rifle", nameZh: "步枪" },
  { id: "scope", name: "Scope", nameZh: "瞄准镜" },
  { id: "grip", name: "Grip", nameZh: "握把" },
];
const defs = new Map(cards.map((c) => [c.id, c]));
// 两把同名的步枪，两张改装都在第二把上。
const row = [
  { id: "a", defId: "rifle", ownedCardId: "o1" },
  { id: "b", defId: "rifle", ownedCardId: "o2" },
  { id: "c", defId: "scope", ownedCardId: "o3", attachedToOwnedCardId: "o2" },
  { id: "d", defId: "grip", ownedCardId: "o4", attachedToOwnedCardId: "o2" },
];
const zones = [{ id: "p1-hand", cards: [] }, { id: "p2-hero-x", cards: row }];

test("选武器时只有装着改装的那把带上改装名", () => {
  assert.equal(weaponLabel("步枪", zones, cards, "a"), "步枪");
  assert.equal(weaponLabel("步枪", zones, cards, "b"), "步枪（瞄准镜、握把）");
  assert.equal(weaponLabel("徒手", zones, cards, "不在桌上"), "徒手");
});

test("改装牌说得出装在哪件武器上", () => {
  assert.equal(weaponOf(row, defs, row[2]), "步枪");
  assert.equal(weaponOf(row, defs, row[0]), null);
  assert.equal(weaponOf(row.slice(2), defs, row[2]), null);
});

// 下面几条：换了武器以后，详情的攻击骰和电跟着手上的武器走。巡逻兵的单位定义照起始的旧步枪写（蓝蓝，+1 伤害）。
const pkg = {
  dice: [
    { id: "blue", name: "蓝骰", color: "#00f" },
    { id: "green", name: "绿骰", color: "#0f0" },
    { id: "yellow", name: "黄骰", color: "#ff0" },
    { id: "red", name: "红骰", color: "#f00" },
  ],
  conditions: [{ id: "slow", name: "Slow", nameZh: "迟缓", color: "#888" }],
  cards: [
    { id: "old", name: "旧步枪", weapon: { attack: { type: "ranged", dice: ["blue", "blue"] }, surges: [{ cost: 1, damage: 1 }] } },
    { id: "new", name: "新步枪", weapon: { attack: { type: "ranged", dice: ["green", "yellow"] }, surges: [{ cost: 1, accuracy: 2 }, { cost: 1, damage: 1, pierce: 1 }] } },
    { id: "knife", name: "短刀", weapon: { attack: { type: "melee", dice: ["red"] }, surges: [{ cost: 2, condition: "slow" }] } },
    { id: "club", name: "木棍", weapon: { attack: { type: "melee", dice: ["yellow"] } } },
    { id: "scope", name: "瞄准镜", modification: { weaponType: "ranged", traits: [] } },
    { id: "kit", name: "急救包" },
  ],
  scenarios: [],
};
const ranger = {
  id: "ranger",
  name: "巡逻兵",
  textZh: "机警。",
  health: 10,
  speed: 4,
  attack: { type: "ranged", dice: ["blue", "blue"] },
  defense: [],
  surges: [{ cost: 1, damage: 1, textZh: "单位自己的电。" }],
};
const hero = { id: "f1", owner: "p2", groupId: "g1", unitDefId: "ranger", flags: {} };
const held = (defId, more = {}) => ({ id: `c-${defId}`, defId, faceUp: true, exhausted: false, ownedCardId: `o-${defId}`, ...more });
const table = (cards, more = {}) => ({
  mode: "campaign",
  you: "p2",
  groups: [{ id: "g1", owner: "p2", unitDefId: "ranger", figureIds: ["f1"], heroId: "h1" }],
  figures: [hero],
  zones: [{ id: "p2-hero-h1", owner: "p2", kind: "play", cards }],
  ...more,
});
const show = (view, from = pkg) => {
  const unit = figureFace(ranger, hero, view, from);
  return (renderToStaticMarkup(h(UnitStats, { unit, pkg, health: false })) + renderToStaticMarkup(h(UnitAbilities, { unit }))).replace(/<svg.*?<\/svg>/g, "").replace(/<[^>]*>/g, " ").replace(/\s+/g, " ").trim();
};

test("换了武器，详情写新武器的攻击骰和电，不再写起始武器的", () => {
  assert.equal(show(table([held("new"), held("kit")])), "速度 4 远程攻击骰 绿 黄 防御骰 无 机警。 1 +2 距离 1 +1 伤害，穿透 1");
  // 对方看同一个英雄，牌区是公开的，结果一样。
  assert.equal(show(table([held("new")], { you: "p1" })), show(table([held("new")])));
});

test("两件武器分开写并标武器名，没有电的那件只写骰子", () => {
  assert.equal(show(table([held("new"), held("knife")])), "速度 4 新步枪 远程 绿 黄 短刀 近战 红 防御骰 无 机警。 新步枪 1 +2 距离 1 +1 伤害，穿透 1 短刀 2 目标获得迟缓");
  assert.equal(show(table([held("club"), held("knife")])), "速度 4 木棍 近战 黄 短刀 近战 红 防御骰 无 机警。 短刀 2 目标获得迟缓");
  // 装着的改装跟在武器名后面，两把同名的也分得清。
  const twin = [held("new"), held("new", { id: "c2", ownedCardId: "o2" }), held("scope", { attachedToOwnedCardId: "o2" })];
  assert.deepEqual(heldWeapons(hero, table(twin), pkg).map((w) => w.name), ["新步枪", "新步枪（瞄准镜）"]);
});

test("没有能用的武器、场景也没写徒手：照单位自己的写", () => {
  const own = "速度 4 远程攻击骰 蓝 蓝 防御骰 无 机警。 1 单位自己的电。";
  assert.equal(show(table([held("kit")])), own);
  // 被收走（翻面）、停用、整个区停用的都不算；横置的照样能用。
  assert.equal(show(table([held("new", { faceUp: false })])), own);
  assert.equal(show(table([held("new", { disabled: true })])), own);
  assert.equal(show(table([], { zones: [{ id: "p2-hero-h1", owner: "p2", kind: "play", disabled: true, cards: [held("new")] }] })), own);
  assert.match(show(table([held("new", { exhausted: true })])), /绿 黄/);
});

test("剧情收走装备：没轮到他行动也写徒手的骰子，不列起始武器的电；拿回武器就换回来", () => {
  const fist = { unitDefId: "ranger", unarmed: true, attack: { type: "melee", dice: ["green", "yellow"] } };
  const scene = (...attackOverrides) => ({ ...pkg, scenarios: [{ id: "cell", attackOverrides }] });
  const at = (cards, more) => table(cards, { scenarioId: "cell", trackers: [], ...more });
  const own = "速度 4 远程攻击骰 蓝 蓝 防御骰 无 机警。 1 单位自己的电。";
  const bare = "速度 4 近战攻击骰 绿 黄 防御骰 无 机警。";
  assert.equal(show(at([held("new", { faceUp: false })]), scene(fist)), bare);
  assert.match(show(at([held("new")]), scene(fist)), /远程攻击骰 绿 黄 .* 1 \+2 距离/);
  // 场景给了徒手的电就照它列。
  assert.equal(show(at([]), scene({ ...fist, surges: [{ cost: 1, textZh: "推开。" }] })), `${bare} 1 推开。`);
  // 写给别的单位、另一方、别的场景的不算。
  assert.equal(show(at([]), scene({ ...fist, unitDefId: "guard" })), own);
  assert.equal(show(at([]), scene({ ...fist, seat: "p1" })), own);
  assert.equal(show(at([], { scenarioId: "yard" }), scene(fist)), own);
  // 限定了计数器的，数值对上才算。
  const timed = scene({ ...fist, tracker: { id: "locked", value: 1 } });
  assert.equal(show(at([], { trackers: [{ id: "locked", owner: null, value: 1 }] }), timed), bare);
  assert.equal(show(at([], { trackers: [{ id: "locked", owner: null, value: 0 }] }), timed), own);
  // 命中几条时最后一条说了算。
  assert.equal(show(at([]), scene(fist, { unitDefId: "ranger", attack: { type: "ranged", dice: ["red"] } })), own);
});

test("不是战役英雄的单位不看武器", () => {
  const plain = table([held("new")]);
  plain.groups = [{ ...plain.groups[0], heroId: undefined }];
  assert.equal(figureFace(ranger, hero, plain, pkg), ranger);
  assert.deepEqual(surgeSets(ranger).map((s) => [s.from, s.surges.length]), [[undefined, 1]]);
});

test("电有文字用文字，没有就按数值拼", () => {
  assert.equal(surgeText({ cost: 1, damage: 1, text: "Push" }), "Push");
  assert.equal(surgeText({ cost: 1, pierce: 2, blast: 1, cleave: 1 }), "穿透 2，爆炸 1，顺劈 1");
  assert.equal(surgeText({ cost: 1, recoverDamage: 1, recoverStrain: 2 }), "恢复 1 点伤害，恢复 2 点疲劳");
  assert.equal(surgeText({ cost: 1, condition: "slow", conditionOnAttacker: true }, pkg.conditions), "自身获得迟缓");
});

test("掷骰记了用的武器，只列那一件的电", () => {
  const face = figureFace(ranger, hero, table([held("new"), held("knife"), held("club")]), pkg);
  const list = (id) => surgeSets(face, id).map((s) => [s.from, s.surges.length]);
  assert.deepEqual(list("c-knife"), [[undefined, 1]]);
  // 用的那件没有电，就没有可花的，不拿别的武器的来凑。
  assert.deepEqual(list("c-club"), []);
  // 没记，或者那件已经不在手上：都列出来。
  assert.deepEqual(list(undefined), [["新步枪", 2], ["短刀", 1]]);
  assert.deepEqual(list("不在手上"), list(null));
});

test("底座上亮哪一把：正在行动的那枚刚掷的那一枪；换了人、别人又掷过、换了轮都不算", () => {
  const roll = { id: "r1", seq: 5, kind: "attack", attackerFigureId: hero.id, weaponCardId: "c-knife" };
  const at = (more) => weaponInUse({ rolls: [roll], log: [], activation: { figureId: hero.id }, ...more });
  assert.equal(at(), "c-knife");
  assert.equal(at({ activation: { figureId: "别人" } }), null);
  assert.equal(at({ rolls: [roll, { ...roll, id: "r2", attackerFigureId: "别人", weaponCardId: null }] }), null);
  assert.equal(at({ log: [{ seq: 6, kind: "round.start", text: "进入第 2 回合" }] }), null);
});
