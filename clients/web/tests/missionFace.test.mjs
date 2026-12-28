// 选下一关时每个候选写了什么：牌面上的地点、是谁的支线、奖励，议程和威胁任务对指挥官方的影响。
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
const { cardBrief, MissionPicks } = await vite.ssrLoadModule("/src/campaign/MissionFace.tsx");
const { stillThere } = await vite.ssrLoadModule("/src/campaign/cardLook.tsx");
const { linkedMissions } = await vite.ssrLoadModule("/src/campaign/story.ts");
const { cardIndex } = await vite.ssrLoadModule("/src/campaign/Preparation.tsx");
const { Journey } = await vite.ssrLoadModule("/src/campaign/StoryCampaign.tsx");
const { linkedBook, reserveEffect, sampleChoiceStory, sampleReserveStory, storybooks, storyPackage } = await vite.ssrLoadModule("/src/campaign/storyFixture.ts");

const deck = { personal: [{ cardDefId: "m-old-store", missionId: "old-store", heroUnitDefId: "h-docker" }], chosen: [], random: [{ cardDefId: "m-fog-yard", missionId: "fog-yard" }], chooseCount: 0, randomCount: 1, drawAfterFirst: 2, drawAfterSide: 1 };
const page = (progress, { sideDeck = deck, cards = [], hold = null, book = storybooks[0] } = {}) =>
  renderToStaticMarkup(
    createElement(Journey, {
      book: { ...book, preparation: { decks: [], sideDeck } },
      progress: { ...sampleChoiceStory, ...progress },
      pkg: { ...storyPackage, cards: [...storyPackage.cards, ...cards] },
      onStart: () => {},
      hold,
    }),
  );
const count = (html, text) => html.split(text).length - 1;

test("任务牌分成地点、英雄、奖励和由头，认不出的不写", () => {
  assert.deepEqual(cardBrief({ textZh: "地点\u3000灰港。\n时期\u30002～4。\n英雄\u3000码头工。\n奖励\u3000盟友「领航员」。\n\n第二段。\n\n第三段。" }), { place: "灰港", hero: "码头工", prize: "盟友「领航员」", tease: "第二段。" });
  assert.deepEqual(cardBrief({ textZh: "灰港 · 货场。" }), { place: undefined, hero: undefined, prize: undefined, tease: undefined });
  assert.equal(cardBrief({}).tease, undefined);
});

test("几个候选：两席都看得到打什么、奖励什么，能开的一席才有按钮", () => {
  for (const [you, buttons] of [["p2", 2], ["p1", 0]]) {
    const html = page({ you });
    for (const text of ["灰港 · 仓库区，码头工的个人支线", "仓库的封条是新的", "奖励：「旧船钩」奖励牌", "奖励：盟友「领航员」"]) assert.equal(count(html, text), 1, `${you} ${text}`);
    assert.equal(count(html, "开始任务"), buttons, you);
  }
});

test("整备没做完时只写名字，不把牌面摆出来", () => {
  assert.equal(count(page({ you: "p2" }, { hold: "整备完再开下一个任务" }), "奖励："), 0);
});

test("只有一关可打：牌面摆在上面那一条里，任务名不写两遍", () => {
  const html = page({ you: "p2", next: ["old-store"] });
  const bar = html.slice(html.indexOf("jr-now"), html.indexOf("jr-view"));
  assert.equal(count(bar, "旧仓库的补给"), 1);
  assert.equal(count(bar, "奖励：「旧船钩」奖励牌"), 1);
  assert.equal(count(bar, "开始任务"), 1);
});

test("议程加进来的支线：牌上的奖励是给指挥官方的，写成不打会怎样", () => {
  const agenda = { id: "a-light", name: "灯塔换岗", deck: "agenda", textZh: "地点\u3000灯塔。\n奖励\u3000「悬赏」奖励牌。", preparation: { agendaKind: "sideMission", missionId: "side-1", otherSideMissionRewardCardDefId: "c-cover" } };
  const mine = { next: ["old-store", "side-1"], agendaSideMissionIds: ["side-1"] };
  const html = page(mine, { cards: [agenda] });
  assert.equal(count(html, "先打别的支线，守备军就得到「火力压制」"), 1);
  assert.equal(count(html, "悬赏"), 0);
  // 同一关在这本书里是普通支线时，不拿议程牌来配。
  assert.equal(count(page({ ...mine, agendaSideMissionIds: null }, { cards: [agenda] }), "先打别的支线"), 0);
});

test("威胁任务写明打完之前指挥官方一直有什么", () => {
  const threat = { cards: [{ cardDefId: "m-fog-yard", missionId: "fog-yard", rewardCardDefId: "c-rush" }], drawAfterFirst: 1 };
  assert.equal(count(page({}, { sideDeck: { ...deck, random: [], threat } }), "打完这关之前，守备军一直有「快速推进」"), 1);
});

/** 奖励那一行：能点开的每个按钮写什么。 */
const prizes = (html) => html.split('class="jr-prize"').slice(1).map((r) => r.slice(r.indexOf(">") + 1, r.indexOf("</button>")).replace(/<[^>]*>/g, ""));

test("奖励有牌的能点开看：一样时整句是按钮，两样时原话在前、各给一个", () => {
  assert.deepEqual(prizes(page({ next: ["old-store", "fog-yard"] })), ["奖励：「旧船钩」奖励牌", "奖励：盟友「领航员」"]);
  const both = page({ next: ["lighthouse"] }, { book: linkedBook });
  assert.deepEqual(prizes(both), ["旧船钩", "领航员"]);
  assert.equal(count(both, "奖励：「旧船钩」奖励牌和盟友「领航员」"), 1);
  // 牌面中文没写奖励，用奖励的名字；内容包里没有这张牌，只写字。
  const cards = [{ id: "m-lighthouse", name: "灯塔", deck: "mission", rewardCardDefId: "r-hook" }];
  assert.deepEqual(prizes(page({ next: ["lighthouse"] }, { book: linkedBook, cards })), ["奖励：「旧船钩」"]);
  const lost = page({ next: ["old-store"] }, { cards: [{ ...storyPackage.cards.find((c) => c.id === "m-old-store"), rewardCardDefId: "nowhere" }] });
  assert.equal(count(lost, "奖励：「旧船钩」奖励牌"), 1);
  assert.deepEqual(prizes(lost), []);
});

test("主线几选一：书里标了任务牌就摆牌面，没标的只有名字", () => {
  const next = ["broken-bridge", "lighthouse"];
  assert.equal(count(page({ next }, { book: linkedBook }), "jr-look"), 2);
  assert.equal(count(page({ next }), "jr-look"), 0);
  // 标了的优先于牌堆配置里写的。
  const book = { ...storybooks[0], missions: storybooks[0].missions.map((m) => (m.id === "old-store" ? { ...m, cardDefId: "m-lighthouse" } : m)) };
  assert.equal(count(page({ next: ["old-store"] }, { book }), "三天没亮的灯"), 1);
});

test("打完一关当场定下一关：任务牌、选这个和跳过都在，点哪个交哪个", () => {
  const picks = (cards) => renderToStaticMarkup(createElement(MissionPicks, { book: linkedBook, effect: reserveEffect, cards: cardIndex(cards), units: storyPackage.units, you: "p2", busy: false, onPick: () => {} }));
  const html = picks(storyPackage.cards);
  for (const [text, n] of [["请选择要插入的任务，或跳过", 1], ["桥断在正中间", 1], ["三天没亮的灯", 1], ["选这个", 2], [">跳过<", 1]]) assert.equal(count(html, text), n, text);
  // 少了一张牌，那一关写名字，照样能选。
  const short = picks(storyPackage.cards.filter((c) => c.id !== "m-lighthouse"));
  assert.deepEqual([count(short, "jr-look"), count(short, "灯塔"), count(short, "选这个")], [1, 1, 2]);
});

test("点开的任务牌撤下或换成别的牌，大图跟着收", () => {
  // 每张能看的牌都带着自己的键：两张任务牌、两样奖励。对方开了一关，候选撤下，一个都不剩。
  const keys = (html) => [...html.matchAll(/data-look="([^"]+)"/g)].map((m) => m[1]);
  const open = keys(page({ you: "p1" }));
  assert.deepEqual(open.filter((k) => k.startsWith("mission:")), ["mission:old-store", "mission:fog-yard"]);
  assert.equal(new Set(open).size, 4);
  assert.deepEqual(keys(page({ you: "p1", active: "fog-yard", next: [], choicesBy: null })), []);
  // 还在原处才留着；撤下了收；只剩一关可打时同一个按钮会换成另一关，也收。
  const el = (isConnected, look) => ({ isConnected, dataset: { look } });
  const at = (e) => stillThere({ key: "mission:old-store", el: e });
  assert.deepEqual([at(el(true, "mission:old-store")), at(el(false, "mission:old-store")), at(el(true, "mission:fog-yard"))], [true, false, false]);
});

test("选关走一步就要重读战役包：正在打的、定下的下一关、本席能选的变了才算", () => {
  const next = ["old-store", "fog-yard"];
  const options = next.map((id) => ({ id: `mission:${id}`, label: id }));
  const mine = { ...sampleChoiceStory, choice: { id: "campaign:3:s", optionCount: 3, options: [...options, { id: "skip", label: "跳过" }] } };
  assert.equal(linkedMissions(mine), "old-store,fog-yard");
  // 对方在选，自己还看不到是哪几张牌。
  assert.equal(linkedMissions({ ...sampleChoiceStory, choice: { optionCount: 3 } }), "");
  assert.equal(linkedMissions({ ...sampleChoiceStory, active: "fog-yard", next: [], choicesBy: null }), "fog-yard");
  assert.equal(linkedMissions({ ...sampleChoiceStory, next: ["lighthouse"], choicesBy: null }), "lighthouse");
  assert.equal(linkedMissions(sampleReserveStory("p2")), "broken-bridge,lighthouse");
  assert.equal(linkedMissions(sampleReserveStory("p1")), "");
});
