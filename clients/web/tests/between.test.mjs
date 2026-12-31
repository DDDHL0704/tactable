// 两关之间几屏的算法：简报里规则从哪段起、剧情选项写出结果、改装装在哪、开局谁先谁后。写法同 prepCards.test.mjs。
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
const { splitBrief } = await vite.ssrLoadModule("/src/campaign/StoryParts.tsx");
const { optionOutcomes } = await vite.ssrLoadModule("/src/campaign/outcomes.ts");
const { mountsOf, withWish } = await vite.ssrLoadModule("/src/campaign/mounts.ts");
const { cardIndex, editLoadout, LoadoutPanel, PrepRound } = await vite.ssrLoadModule("/src/campaign/Preparation.tsx");
const { prepRound } = await vite.ssrLoadModule("/src/campaign/prepFixture.ts");
const { openingOrder } = await vite.ssrLoadModule("/src/campaign/nextStep.ts");

test("简报：第一段讲规则的起都算规则，对话和写“你们”的不算", () => {
  const brief = "码头上起了雾。\n你们摸到仓库门口，门锁着，不能硬闯。\n仓库大门上锁。\n配电箱生命 4。";
  assert.deepEqual(splitBrief(brief), { tale: "码头上起了雾。\n你们摸到仓库门口，门锁着，不能硬闯。", rules: "仓库大门上锁。\n配电箱生命 4。" });
  assert.deepEqual(splitBrief("码头上起了雾。"), { tale: "码头上起了雾。", rules: "" });
});

const box = (id, x) => ({ id, defId: "box", x, y: 2, health: 4 });
const table = {
  you: "p1",
  tokens: [box("t1", 1), box("t2", 8)],
  trackers: [{ id: "threat", value: 3 }],
  story: {
    mapStageId: "initial",
    script: {
      tokens: [{ ref: "a", defId: "box" }, { ref: "b", defId: "box" }],
      regions: [{ id: "west", name: "西侧", cells: [[1, 1], [2, 1]] }, { id: "east", name: "东侧", cells: [[8, 1]] }],
      events: [
        { id: "harden", actions: ["a", "b"].map((ref) => ({ type: "object.set", target: { kind: "token", ref }, attackable: { health: 7, defense: { block: 1 } } })) },
        { id: "harden-one", actions: [{ type: "object.set", target: { kind: "token", ref: "a" }, attackable: { health: 7 } }] },
        { id: "west", actions: [{ type: "deploy", placement: { origin: { kind: "deploymentRegions", regionIds: ["west"] } } }] },
        { id: "east", actions: [{ type: "deploy", placement: { origin: { kind: "deploymentRegions", regionIds: ["east"] } } }] },
        { id: "alarm", actions: [{ type: "tracker.adjust", id: "threat", delta: 2 }] },
      ],
    },
  },
};
const outcomes = (ids, view = table) => optionOutcomes(view, { dice: [] }, [], ids.map((id) => ({ id })));

test("剧情选项写清数字变成多少", () => {
  const map = outcomes(["harden", "alarm"]);
  assert.equal(map.get("harden").says, "生命 4→7，防御 1 格挡");
  assert.deepEqual(map.get("harden").spots.map((s) => s.tokenId), ["t1", "t2"]);
  assert.equal(map.get("alarm").says, "威胁 3→5");
});

test("只点名其中一个、桌面上分不出是哪个时，不标位置", () => {
  const one = outcomes(["harden-one", "alarm"]).get("harden-one");
  assert.deepEqual(one, { spots: [], says: "生命 7" });
});

test("两处部署点都标出来；英雄方没有剧本就什么都不写", () => {
  const map = outcomes(["west", "east"]);
  assert.deepEqual([map.get("west").spots.length, map.get("east").spots.length], [2, 1]);
  assert.equal(outcomes(["west"], { ...table, you: "p2" }).size, 0);
});

test("只给英雄方看的事件和动作不带出来；威胁到顶就停；看不到的计数不当 0", () => {
  const events = [
    { id: "secret", audience: "only:p2", actions: [{ type: "tracker.adjust", id: "threat", delta: 4 }] },
    { id: "half", actions: [{ type: "tracker.adjust", id: "threat", delta: 1 }, { type: "object.set", audience: "only:p2", target: { kind: "token", ref: "a" }, attackable: { health: 9 } }] },
    { id: "flood", actions: [{ type: "tracker.adjust", id: "threat", delta: 30 }] },
    { id: "unknown", actions: [{ type: "tracker.adjust", id: "threat", delta: { trackerId: "hidden" } }] },
  ];
  const map = outcomes(["secret", "half", "flood", "unknown"], { ...table, story: { ...table.story, script: { ...table.story.script, events } } });
  assert.deepEqual(map.get("secret"), { spots: [], says: "" });
  assert.deepEqual(map.get("half"), { spots: [], says: "威胁 3→4" });
  assert.equal(map.get("flood").says, "威胁 3→20");
  assert.equal(map.get("unknown").says, "");
});

const gun = { attack: { type: "ranged", dice: [] }, modificationSlots: 1 };
const cards = cardIndex([{ id: "gun", name: "信号枪", weapon: gun }, { id: "hook", name: "铁钩", weapon: { attack: { type: "melee", dice: [] }, modificationSlots: 1 } }, { id: "scope", name: "瞄准镜", modification: { weaponType: "ranged", traits: ["瞄具"] } }]);
const own = (id, heroId = "h1") => ({ id: `o-${id}`, cardDefId: id, seat: "p2", heroId, source: "purchase", visibility: "all" });
const bag = [own("gun"), own("hook"), own("scope")];

test("改装能装到哪把：类型对得上、在同一个人手里；说过先不装就不再问", () => {
  const [m] = mountsOf(bag, cards, {});
  assert.deepEqual([m.on, m.can.map((w) => w.id), m.asked], [null, ["o-gun"], false]);
  assert.equal(mountsOf(bag, cards, { "o-scope": "o-gun" })[0].on.id, "o-gun");
  assert.equal(mountsOf(bag, cards, { "o-scope": "" })[0].asked, true);
  assert.deepEqual(mountsOf([own("gun", "h2"), own("scope")], cards, {})[0].can, []);
});

const loadout = { items: bag.map((o) => ({ ownedCardId: o.id, itemCategory: "weapon", transferable: true })), plan: null, limits: { armor: 1, weapon: 2, equipment: 2 } };
test("记下的装法合进关前方案；没有要改的就不存", () => {
  const draft = withWish(loadout, bag, cards, { "o-scope": "o-gun" });
  assert.deepEqual(editLoadout(loadout, bag, cards, draft).next.weaponAttachments, [{ modificationOwnedCardId: "o-scope", weaponOwnedCardId: "o-gun" }]);
  assert.equal(withWish(loadout, bag, cards, { "o-scope": "" }), null);
});

test("关前整理：能装却没装的改装一眼看得到，栏自己展开", () => {
  const html = renderToStaticMarkup(createElement(LoadoutPanel, { edit: editLoadout(loadout, bag, cards, null), heroes: [{ id: "h1", unitDefId: "u1", name: "码头工" }], cards, busy: false, onChange: () => {}, onSave: () => {} }));
  assert.match(html, /^<details[^>]* open/);
  assert.match(html, /1 件改装没装/);
  assert.match(html, /<li class="loose">/);
});

test("刚买的改装：底栏上面当场问装在哪", () => {
  const mount = { mod: { id: "m1", cardDefId: "k-scope", heroId: "a" }, on: null, can: [{ id: "w1", cardDefId: "k-crowbar", heroId: "a" }], asked: false };
  const html = renderToStaticMarkup(createElement(PrepRound, { ...prepRound("trade", "p2"), mounts: [mount] }));
  assert.match(html, /class="prep-mount/);
  assert.match(html, /先不装/);
});

test("开局顺序：两席看同一条，做完的、正在做的、没到的分得开", () => {
  const states = (prep) => openingOrder(prep)?.map((s) => [s.seat, s.state]);
  const pick = { built: false, needsChoice: true, revealed: [], remaining: 0 };
  assert.deepEqual(states({ setupComplete: false, sideDeck: pick }), [["p1", "inProgress"], ["p2", "waiting"], [null, "waiting"]]);
  assert.deepEqual(states({ setupComplete: true, sideDeck: pick }), [["p1", "finished"], ["p2", "inProgress"], [null, "waiting"]]);
  assert.deepEqual(states({ setupComplete: false }), [["p1", "inProgress"], [null, "waiting"]]);
  assert.equal(states({ setupComplete: true, sideDeck: { ...pick, built: true } }), undefined);
  assert.equal(openingOrder(null), null);
});
