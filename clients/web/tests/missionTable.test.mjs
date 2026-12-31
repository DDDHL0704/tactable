// 战役牌桌上常驻的东西：英雄状态、团队余额、牌上的“使用”、骰卡写用什么打、指挥官方的剧本。
// 跑法：cd clients/web && npm test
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
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const load = (path) => vite.ssrLoadModule(path);
const { missionPackage: pkg, missionView } = await load("/src/table/missionFixture.ts");
const { purseOf, cratesOwed } = await load("/src/table/purse.ts");
const { usesByCard } = await load("/src/table/cardUses.ts");
const { attackWith } = await load("/src/table/weapons.ts");
const { figureFace } = await load("/src/table/activation.ts");
const { HeroVitals, HeroWeapons } = await load("/src/table/HeroVitals.tsx");
const { CardRow } = await load("/src/table/CardArea.tsx");
const { scriptFor, scriptRows, scriptProse, scriptWords, triggerText } = await load("/src/campaign/scriptText.ts");

const book = pkg.storybooks[0];
const hero = missionView("p2");
/** 只留字，标签之间用空格隔开。 */
const textOf = (el) => renderToStaticMarkup(el).replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();
const faceOf = (f) => figureFace(pkg.units.find((u) => u.id === f.unitDefId), f, hero, pkg);

test("英雄的生命、疲劳、速度、经验、状态和武器直接写在卡上", () => {
  const f = hero.figures.find((x) => x.id === "mf0");
  const face = faceOf(f);
  const vitals = textOf(createElement(HeroVitals, { figure: f, face, pkg, xp: 2 }));
  assert.match(vitals, /生命 8 \/ ?12 疲劳 2 \/ ?4 速度 4 经验 2 流血/);
  assert.match(textOf(createElement(HeroWeapons, { face, pkg })), /短管卡宾枪/);
  // 没有武器牌的写自带攻击的方式。
  assert.match(textOf(createElement(HeroWeapons, { face: { ...face, weapons: [] }, pkg })), /近战/);
  // 读不到存档（旁观）就不写经验。
  assert.doesNotMatch(textOf(createElement(HeroVitals, { figure: f, face, pkg })), /经验/);
});

test("余额取英雄方的信用点和每位英雄的经验", () => {
  const values = [
    { name: "信用点", value: 400, resource: "credits" },
    { name: "经验", value: 2, resource: "xp", heroId: "a" },
    { name: "经验", value: 0, resource: "xp", heroId: "b" },
    { name: "声望", value: 9 },
  ];
  assert.deepEqual(purseOf({ p1: { values: [{ name: "x", value: 1, resource: "credits" }] }, p2: { values } }), { credits: 400, xp: { a: 2, b: 0 } });
  assert.equal(purseOf({ p1: { values: [] }, p2: { values: [] } }).credits, null);
});

test("物资箱按每箱金额算任务结束能拿多少，没领过和结算后不写", () => {
  assert.deepEqual(cratesOwed(hero, book), { count: 3, credits: 150 });
  assert.deepEqual(cratesOwed(hero, null), { count: 3, credits: null });
  assert.equal(cratesOwed({ ...hero, story: { ...hero.story, supplyCrates: null } }, book), null);
  assert.equal(cratesOwed({ ...hero, campaignTaskStatus: "settled" }, book), null);
  // 花光了但开过：入口留着，不写能换多少。
  const spent = (opened) => ({ ...hero, story: { ...hero.story, supplyCrates: { total: 0, byHero: {}, opened } } });
  assert.deepEqual(cratesOwed(spent(hero.story.supplyCrates.opened), book), { count: 0, credits: null });
  assert.equal(cratesOwed(spent([]), book), null);
});

test("能用的能力按来源牌分开，牌上才有“使用”", () => {
  const uses = usesByCard(hero);
  assert.deepEqual([...uses.keys()].sort(), ["mc0-1", "mc0-2"]);
  const other = { id: 'content:["demo","skill","mf0"]', type: "effect.activate", label: "单位能力", enabled: true };
  assert.equal(usesByCard({ ...hero, action: { ...hero.action, available: [other] } }).size, 0);
  // 服务器写明了来源牌就照它的，不看编号。
  const told = { ...other, cardId: "mc0-3" };
  assert.deepEqual([...usesByCard({ ...hero, action: { ...hero.action, available: [told] } }).keys()], ["mc0-3"]);

  const cards = hero.zones.find((z) => z.id === "p2-hero-m-scout").cards;
  const noop = () => {};
  const html = renderToStaticMarkup(
    createElement(CardRow, { kind: "play", cards, defs: new Map(pkg.cards.map((c) => [c.id, c])), seat: "p2", mine: true, hero: true, fold: true, uses, onUse: noop, onMove: noop, onExhaust: noop, onRemove: noop }),
  );
  assert.equal(html.match(/>使用</g)?.length, 2);
  assert.doesNotMatch(html, /<button[^>]*>(横置|弃掉)/);
});

test("骰卡写武器名和近战远程，没有武器牌写自带攻击的方式", () => {
  const roll = hero.rolls[0];
  assert.deepEqual(attackWith(roll, hero, pkg), { name: "短管卡宾枪", kind: "远程" });
  assert.deepEqual(attackWith({ ...roll, weaponCardId: null, measure: { distance: 1, los: true, ranged: false } }, hero, pkg), { name: null, kind: "近战" });
  // 没有测距的记录看攻击方这一面。
  assert.equal(attackWith({ ...roll, weaponCardId: null, measure: null }, hero, pkg, { attack: { type: "melee" } }).kind, "近战");
});

test("剧本只给指挥官方：就算数据带过来了，英雄方和旁观者也拿不到", () => {
  const command = missionView("p1");
  assert.ok(scriptFor(command));
  assert.equal(scriptFor({ ...command, you: "p2" }), null);
  assert.equal(scriptFor({ ...command, you: null }), null);
  assert.equal(scriptFor(hero), null);
});

test("剧本按顺序列事件，选项跟在让人选的那条下面，触发条件写成一句话", () => {
  const script = scriptFor(missionView("p1"));
  const words = scriptWords(script, pkg, book);
  const rows = scriptRows(script).map(({ event, options }) => [event.name, triggerText(event, words), options.map((o) => triggerText(o, words, event))]);
  assert.deepEqual(rows, [
    ["加固", "中门打开时", ["", ""]],
    ["封锁", "回合结束，且「加固」在本回合触发时", ["", "限中门开着时"]],
    ["换岗", "第 5 回合开始时", []],
  ]);
  assert.deepEqual(script.results.map((r) => triggerText(r, words)), ["4 个终端全部被摧毁时", "第 6 回合结束，或全体英雄负伤时"]);
});

test("连指挥官方也要瞒住的事件不列；条件里的“或”不会读错范围；说过的话不重复", () => {
  const script = { results: [], events: [{ id: "a", name: "甲", audience: "only:p2" }, { id: "b", name: "乙", audience: "p2" }] };
  assert.deepEqual(scriptRows(script).map((r) => r.event.id), ["b"]);
  const words = scriptWords(script, pkg, null);
  const down = { type: "figure", state: "defeated", selector: { unitDefId: "u-heavy" } };
  const late = { type: "round", timing: "end", rounds: [3] };
  assert.equal(triggerText({ when: { type: "all", conditions: [{ type: "any", conditions: [down, late] }, down, down] } }, words), "（重装兵被击败，或第 3 回合结束），且重装兵被击败时");
  assert.equal(triggerText({ when: { type: "manual" } }, words), "由你判断时机");
  assert.deepEqual(scriptProse({ id: "x", name: "锁门：关上并锁住。", story: { text: "锁门：关上并锁住。" }, hint: { text: "再检查一遍。" } }), { title: "锁门：关上并锁住。", story: "", hint: "再检查一遍。" });
});
