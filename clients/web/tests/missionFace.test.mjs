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
const { cardBrief } = await vite.ssrLoadModule("/src/campaign/MissionFace.tsx");
const { Journey } = await vite.ssrLoadModule("/src/campaign/StoryCampaign.tsx");
const { sampleChoiceStory, storybooks, storyPackage } = await vite.ssrLoadModule("/src/campaign/storyFixture.ts");

const deck = { personal: [{ cardDefId: "m-old-store", missionId: "old-store", heroUnitDefId: "h-docker" }], chosen: [], random: [{ cardDefId: "m-fog-yard", missionId: "fog-yard" }], chooseCount: 0, randomCount: 1, drawAfterFirst: 2, drawAfterSide: 1 };
const page = (progress, { sideDeck = deck, cards = [], hold = null } = {}) =>
  renderToStaticMarkup(
    createElement(Journey, {
      book: { ...storybooks[0], preparation: { decks: [], sideDeck } },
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
