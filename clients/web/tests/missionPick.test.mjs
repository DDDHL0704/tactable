// 选关屏：每种情形最上面写什么、主键是什么、另一席有没有键；影响只写公开的；线怎么走。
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
// 进房键上写什么要看本机读没读过简报。
globalThis.localStorage = { getItem: () => null, setItem: () => {}, removeItem: () => {} };
const { MissionPick, overloaded, wire } = await vite.ssrLoadModule("/src/campaign/MissionPick.tsx");
const { nextStep } = await vite.ssrLoadModule("/src/campaign/nextStep.ts");
const { sampleCampaignStory, sampleChoiceStory, sampleCrowdedStory, samplePlot, samplePlotStory, sampleReserveStory, storybooks, storyPackage } = await vite.ssrLoadModule("/src/campaign/storyFixture.ts");

const book = storybooks[0];
const none = () => {};
const page = (progress, more = {}) =>
  renderToStaticMarkup(
    createElement(MissionPick, {
      book, progress, owned: [], busy: false,
      onStart: none, onChoose: none, onAbandon: none, onChoices: none, onSkip: none, onUndo: none, onAside: none,
      ...more,
      pkg: { ...storyPackage, cards: [...storyPackage.cards, ...(more.cards ?? [])] },
    }),
  );
const text = (html) => html.replace(/<[^>]*>/g, "|").replace(/\|+/g, "|");
const call = (html) => /<header class="pg-line[^"]*"[^>]*><strong>(.*?)<\/strong>/.exec(html)[1];
/** 底座上的键：名字，按不了的加 ×，这一步该按的加 *。 */
const keys = (html) =>
  [...(html.split('class="pg-dock"')[1] ?? "").matchAll(/<button([^>]*)><span>(.*?)<\/span>(?:<small>(.*?)<\/small>)?/g)].map(
    ([, attrs, name, note]) => `${/pg-key go/.test(attrs) ? "*" : ""}${/disabled/.test(attrs) ? "×" : ""}${name}${note ? `（${note}）` : ""}`,
  );

test("轮到自己选：还没点时主键是灰的，几张牌都摆着；对方只能看，没有主键", () => {
  const mine = page({ ...sampleChoiceStory, you: "p2" });
  assert.equal(call(mine), "轮到你选下一关");
  assert.deepEqual(keys(mine), ["登记翻开的", "×先选一张任务牌"]);
  assert.equal(mine.split("data-goal=").length - 1, 2);
  const other = page({ ...sampleChoiceStory, you: "p1" });
  assert.equal(call(other), "等游击队选下一关");
  assert.match(other, /pg-line wait/);
  assert.deepEqual(keys(other), ["登记翻开的"]);
  // 有牌堆的存档候选由牌堆定，不登记，换成看牌堆。
  assert.deepEqual(keys(page({ ...sampleChoiceStory, you: "p1" }, { pile: { left: 10, view: null } })), ["支线牌堆（剩 10 张）"]);
});

test("只有一关：直接摆开，主键就是出发；带多了、内容包里没有这一关时出发不了", () => {
  const html = page({ ...sampleCampaignStory, you: "p2" });
  assert.deepEqual([call(html), keys(html)], ["可以出发了", ["*出发"]]);
  assert.match(html, /pick-sheet solo/);
  assert.deepEqual(keys(page({ ...sampleCampaignStory, you: "p2" }, { gear: { over: [] } })), ["整理物品", "*出发"]);
  assert.deepEqual(keys(page({ ...sampleCampaignStory, you: "p2" }, { gear: { over: ["码头工"] } })), ["*整理物品（码头工带多了）", "×出发（先把带多的物品放下）"]);
  assert.deepEqual(keys(page({ ...sampleCampaignStory, next: ["nowhere"] })), ["×去不了「nowhere」（内容包里没有这一关的地图）"]);
  // 英雄在整理物品：指挥官方先等着。
  const wait = page({ ...sampleCampaignStory, you: "p1" }, { hold: "英雄正在整理装备" });
  assert.deepEqual([call(wait), keys(wait)], ["英雄正在整理装备", []]);
});

test("当场定下一关：只认本席收到的选项，跳过也在", () => {
  const html = page(sampleReserveStory("p2"));
  assert.equal(call(html), "现在定下一关");
  assert.match(html, /请选择要插入的任务，或跳过/);
  assert.deepEqual(keys(html), ["跳过", "×先选一张任务牌"]);
  assert.deepEqual([...html.matchAll(/data-goal="([^"]+)"/g)].map((m) => m[1]), ["broken-bridge", "lighthouse"]);
});

test("强制任务写还有几个；整备到一半买的，指挥官方能退回", () => {
  const forced = { ...sampleCampaignStory, next: ["side-2"], nextKind: "forced", forcedQueue: ["side-2", "side-3"], reservedMissionId: "lighthouse" };
  const marked = { ...book, missions: book.missions.map((m) => (m.id === "side-2" ? { ...m, kind: "forced" } : m)) };
  const html = page({ ...forced, you: "p1" }, { book: marked, paused: true });
  assert.equal(call(html), "必须先打「渔市的口信」");
  assert.match(html, /之后还有\s1\s个强制任务，打完接着整备/);
  assert.deepEqual(keys(html), ["撤销购买", "*出发"]);
  assert.deepEqual(keys(page({ ...forced, you: "p2" }, { book: marked, paused: true })), ["*出发"]);
  // 已经定下、还没轮到的那关接在“现在”后面。
  assert.match(text(html), /现在\|灯塔\|/);
});

test("一关能打的都没有：能跳过就跳过，登记的打不了就放宽，等对方时没有键", () => {
  const stuck = { ...sampleChoiceStory, next: [], skippableStepId: "s-1" };
  assert.deepEqual([call(page({ ...stuck, you: "p2" })), keys(page({ ...stuck, you: "p2" }))], ["没有能打的可选任务", ["*跳过这一步"]]);
  assert.deepEqual([call(page({ ...stuck, you: "p1", skippableStepId: null })), keys(page({ ...stuck, you: "p1", skippableStepId: null }))], ["等游击队选择", []]);
  const lost = page({ ...sampleChoiceStory, next: [], sideChoices: [], you: "p2" });
  assert.deepEqual([call(lost), keys(lost)], ["登记的支线都不能打了", ["*放宽回全部"]]);
});

test("有任务在打：写正在打哪一关，主键是进房，旁边能放弃", () => {
  const html = page({ ...sampleChoiceStory, active: "fog-yard", next: [], choicesBy: null, you: "p1" }, { activeRoomId: "r" });
  assert.equal(call(html), "正在打「雾中货场」");
  assert.deepEqual(keys(html), ["放弃", "*进房"]);
});

test("选它对指挥官方的影响：威胁任务交回哪张牌，另打支线让对方拿到什么；议程看不见就不写", () => {
  const threat = { ...book, preparation: { decks: [], sideDeck: { personal: [], chosen: [], random: [], chooseCount: 0, randomCount: 0, drawAfterFirst: 1, drawAfterSide: 1, threat: { cards: [{ cardDefId: "m-fog-yard", missionId: "fog-yard", rewardCardDefId: "c-rush" }], drawAfterFirst: 1 } } } };
  assert.match(page({ ...sampleChoiceStory, next: ["fog-yard"], you: "p2" }, { book: threat }), /打完这关，守备军交回「快速推进」/);
  // 只剩一张时大屏直接摆着，用它看议程那关自己写什么；别的支线写对方会得到什么要点开，走查里看。
  const plot = (owned) => page({ ...samplePlotStory, next: ["side-1"], you: "p2" }, { owned, cards: [samplePlot.card] });
  assert.match(plot([samplePlot.owned]), /先打别的支线，守备军就得到「火力压制」/);
  assert.match(plot([samplePlot.owned]), /守备军的议程支线/);
  assert.doesNotMatch(plot([{ ...samplePlot.owned, visibility: "owner" }]), /火力压制/);
});

test("路过的几站：最近四站，谁赢的写在提示里；候选多了排成短名单，不画缠在一起的线", () => {
  const played = ["night-dock", "old-store", "fog-yard", "broken-bridge", "lighthouse"].map((missionId, i) => ({ missionId, winner: i % 2 ? "p1" : "p2", status: "settled" }));
  const html = page({ ...sampleCampaignStory, played, next: ["side-1"] });
  const route = html.slice(html.indexOf("pick-route"), html.indexOf("</ol>"));
  assert.equal(route.split("<li").length - 1, 5);
  assert.doesNotMatch(route, /码头夜袭/);
  assert.match(route, /title="守备军胜"/);
  assert.match(page({ ...sampleCrowdedStory, you: "p2" }), /pick-cards long/);
});

test("线从现在往下，在牌顶上面横过去再落下；正下方的就一条直线", () => {
  assert.equal(wire({ x: 20, y: 40 }, { x: 20, y: 80 }), "M20 40V80");
  assert.equal(wire({ x: 20, y: 40 }, { x: 200, y: 80 }), "M20 40V61L28 69H192L200 77V80");
  assert.equal(wire({ x: 200, y: 40 }, { x: 20, y: 80 }), "M200 40V61L192 69H28L20 77V80");
});

test("谁带多了：超过每类上限，或者同一组带了两件", () => {
  const items = [
    { ownedCardId: "a", itemCategory: "weapon", itemLimitGroup: null, card: {} },
    { ownedCardId: "b", itemCategory: "weapon", itemLimitGroup: null, card: {} },
    { ownedCardId: "c", itemCategory: "armor", itemLimitGroup: "g", card: {} },
    { ownedCardId: "d", itemCategory: "equipment", itemLimitGroup: "g", card: {} },
  ];
  const who = { a: "h1", b: "h1", c: "h2", d: "h2" };
  const heroes = [{ id: "h1", unitDefId: "u", name: "甲" }, { id: "h2", unitDefId: "u", name: "乙" }, { id: "h3", unitDefId: "u", name: "丙" }];
  const edit = (weapon, left = []) => ({ items, holder: (i) => who[i.ownedCardId], carried: (id) => !left.includes(id), loadout: { limits: { weapon, armor: 1, equipment: 3 } } });
  assert.deepEqual(overloaded(edit(1), heroes), ["甲", "乙"]);
  assert.deepEqual(overloaded(edit(2), heroes), ["乙"]);
  assert.deepEqual(overloaded(edit(1, ["a", "d"]), heroes), []);
});

test("谁能开、能登记、能跳过：两席、议程支线、整备没做完", () => {
  const at = (progress, more = {}) => nextStep(book, progress, more);
  const mine = at({ ...samplePlotStory, you: "p2" });
  assert.deepEqual([mine.opens("old-store"), mine.opens("side-1"), mine.canRegister], [true, true, true]);
  const other = at({ ...samplePlotStory, you: "p1" });
  assert.deepEqual([other.opens("old-store"), other.opens("side-1")], [false, false]);
  const held = at({ ...samplePlotStory, you: "p2", skippableStepId: "s" }, { hold: true });
  assert.deepEqual([held.opens("old-store"), held.opens("side-1"), held.skipId], [false, false, null]);
  assert.equal(at({ ...samplePlotStory, you: "p2" }, { sideDeck: true }).canRegister, false);
  // 主线两选一不登记；主线排在支线前面。
  assert.equal(at({ ...sampleChoiceStory, next: ["broken-bridge", "lighthouse"], you: "p2" }).canRegister, false);
  assert.deepEqual(at({ ...sampleChoiceStory, next: ["old-store", "broken-bridge"] }).candidates, ["broken-bridge", "old-store"]);
  assert.equal(at({ ...sampleCampaignStory, next: [] }).finished, true);
  assert.equal(at({ ...sampleCampaignStory, next: [], waitingFor: "p2" }).finished, false);
});
