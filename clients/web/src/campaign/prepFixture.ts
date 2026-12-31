// 整备页的样例（#/fixture/story?s=prep）：开局设置、升级、买卖，两席各看什么。牌都是占位内容，不连服务器，点了买卖不会动。

import type { CampaignSide, CardDef, Resource, Seat } from "../api/types";
import { cardIndex, type PrepRound, type PrepSetup } from "./Preparation";
import { storybooks } from "./storyFixture";
import type { OwnedCard, PreparationDeck, PreparationState } from "./story";

export type PrepStep = "setup" | "upgrade" | "trade";

/** 一叠牌：编号、名字、价钱、牌面文字。 */
const pile = (deck: string, list: [string, string, number, string][]): CardDef[] => list.map(([id, name, cost, text]) => ({ id, name, deck, cost, text }));
const docker = pile("码头工", [
  ["k-hook", "搬运钩", 0, "近战攻击。花 1 点电，加 1 点伤害。"],
  ["k-lift", "扛得动", 1, "你可以带着任务物品多走 2 格。"],
  ["k-shove", "推开", 1, "使用：把一枚相邻的敌人推开 1 格。"],
  ["k-brace", "站稳", 2, "被攻击时可以横置这张牌，加 1 点格挡。"],
  ["k-roar", "吼一嗓子", 3, "使用：3 格内的友方各恢复 1 点疲劳。"],
  ["k-wall", "人墙", 4, "相邻的友方被攻击时，你可以替他当目标。"],
]);
const medic = pile("随船医生", [
  ["k-case", "药箱", 0, "使用：一名相邻的友方恢复 2 点生命。"],
  ["k-stitch", "缝合", 1, "恢复生命时，多恢复 1 点。"],
  ["k-calm", "别慌", 2, "使用：去掉一名友方的一个状态。"],
  ["k-dose", "加倍剂量", 4, "每个任务一次：一名友方恢复 5 点生命。"],
]);
const watch = pile("巡夜", [
  ["k-patrol", "巡逻路线", 0, "回合开始时，一枚友方棋子可以走 1 格。"],
  ["k-lamp", "探照灯", 1, "横置：3 格内的敌人这回合不能隐匿。"],
  ["k-bell", "敲钟", 2, "横置：一组已经激活过的部署组转为待命。"],
  ["k-curfew", "宵禁", 4, "每轮第一次有敌人开门，他受到 1 点疲劳。"],
]);
const dogs = pile("缉私犬", [
  ["k-dog", "缉私犬", 0, "开局时多部署一条缉私犬。"],
  ["k-scent", "闻着味了", 2, "缉私犬攻击时加 1 点距离。"],
]);
const goods = pile("商店", [
  ["k-flare-gun", "信号枪", 250, "远程攻击。命中后目标不能隐匿。"],
  ["k-raincoat", "油布雨衣", 100, "每个任务一次：重掷一颗防御骰。"],
  ["k-crowbar", "撬棍", 400, "近战攻击。撬门、撬箱子时多加 1 颗骰子。"],
  ["k-scope", "旧瞄准镜", 300, "装在远程武器上：加 1 点距离。"],
]);
// 比牌要看骰子、电和改装槽。
const arms = (id: string, more: Partial<CardDef>) => Object.assign([...docker, ...medic, ...goods].find((c) => c.id === id)!, more);
arms("k-hook", { itemCategory: "weapon", weapon: { attack: { type: "melee", dice: ["atk-heavy"] }, surges: [{ cost: 1, damage: 1 }], modificationSlots: 1 } });
arms("k-flare-gun", { itemCategory: "weapon", weapon: { attack: { type: "ranged", dice: ["atk-precise", "atk-precise"] }, surges: [{ cost: 1, accuracy: 2 }] } });
arms("k-crowbar", { itemCategory: "weapon", weapon: { attack: { type: "melee", dice: ["atk-heavy", "atk-precise"] }, surges: [{ cost: 1, damage: 1 }, { cost: 1, pierce: 1 }], modificationSlots: 2 } });
arms("k-raincoat", { itemCategory: "armor" });
arms("k-scope", { modification: { weaponType: "ranged", traits: ["瞄具"] } });
const plots = pile("议程", [
  ["k-search", "挨家搜查", 1, "打出：英雄方每人受到 1 点疲劳。"],
  ["k-bounty", "悬赏", 2, "打出：下一关开始时多 2 点威胁值。"],
  ["k-block", "封锁码头", 3, "持续：商店少开一档。"],
  ["k-rumor", "放出风声", 1, "打出：看一眼对方下一关带的物品。"],
]);
const cards = cardIndex([...docker, ...medic, ...watch, ...dogs, ...goods, ...plots]);

const ids = (list: CardDef[]) => list.map((c) => c.id);
const PAY: Record<PreparationDeck["kind"], Resource> = { heroClass: "xp", commanderClass: "xp", shop: "credits", agenda: "influence" };
const deck = (id: string, kind: PreparationDeck["kind"], list: CardDef[], more?: Partial<PreparationDeck>): PreparationDeck => ({ id, kind, currency: PAY[kind], cardIds: ids(list), ...more });
const book = {
  ...storybooks[0],
  preparation: {
    decks: [
      deck("d-docker", "heroClass", docker, { unitDefId: "h-docker", startingCardIds: ["k-hook"] }),
      deck("d-medic", "heroClass", medic, { unitDefId: "h-medic", startingCardIds: ["k-case"] }),
      deck("d-watch", "commanderClass", watch, { startingCardIds: ["k-patrol"] }),
      deck("d-dogs", "commanderClass", dogs, { startingCardIds: ["k-dog"] }),
      deck("d-shop", "shop", goods),
      // 前两组同一个目录，分不出叫什么，只列牌；要选一组。
      deck("d-plots-1", "agenda", plots.slice(0, 2)),
      deck("d-plots-2", "agenda", plots.slice(2)),
    ],
    agenda: { setsToChoose: 1, cardsPerSet: 2, draw: 4 },
    shop: { drawPerTier: 2, sellRoundUpTo: 25, sellUnpricedFor: 50 },
  },
};
const heroes = [
  { id: "a", unitDefId: "h-docker", name: "码头工" },
  { id: "b", unitDefId: "h-medic", name: "随船医生" },
];
const own = (id: string, seat: Seat, heroId: string | null, cardDefId: string): OwnedCard => ({ id, seat, heroId, cardDefId, source: "starting", visibility: "all" });
const owned = [own("o1", "p2", "a", "k-hook"), own("o2", "p2", "a", "k-lift"), own("o3", "p2", "b", "k-case"), own("o4", "p2", "b", "k-raincoat"), own("o5", "p1", null, "k-patrol")];
const money = (resource: Resource, value: number, heroId?: string) => ({ name: resource, value, group: null, resource, heroId });
const sides: Record<Seat, CampaignSide> = {
  p1: { values: [money("xp", 2), money("influence", 2)], items: [] },
  p2: { values: [money("credits", 300), money("xp", 3, "a"), money("xp", 1, "b")], items: [] },
};
const noop = () => {};

export const prepSetup = (): Parameters<typeof PrepSetup>[0] => ({
  book, cards, you: "p1", busy: false, onSetup: noop,
  prep: { setupComplete: false, commanderDeckIds: ["d-watch", "d-dogs"], agendaSetIds: ["d-plots-1", "d-plots-2"], agendaSetsToChoose: 1 },
});

/** upgrade 是英雄方在升级，trade 是升级完在买卖（指挥官方那时在买议程）；没轮到的那一席在等。 */
export function prepRound(step: PrepStep, you: Seat): Parameters<typeof PrepRound>[0] {
  const upgrading = step === "upgrade";
  const heroTurn = upgrading || you === "p2";
  const prep: PreparationState = {
    setupComplete: true,
    status: heroTurn ? { p2: "inProgress", p1: "waiting" } : { p2: "finished", p1: "inProgress" },
    classUpgradePending: upgrading && you === "p2",
    shopOffers: upgrading ? [] : [{ tier: "一", cardDefIds: ["k-flare-gun", "k-raincoat"] }, { tier: "二", cardDefIds: ["k-crowbar", "k-scope"] }],
    availableCardIds: upgrading ? [...ids(docker), ...ids(medic)] : ids(goods),
    canUndo: false,
  };
  return {
    book, prep, cards, owned, heroes, you, side: sides[you], units: [], busy: false,
    agenda: heroTurn ? null : { id: "x", options: plots.map((c) => ({ id: `agenda:${c.id}`, label: c.name })) },
    effect: null, discounted: [], sellBlock: null, mounts: [], onMount: noop,
    onEffect: noop, onBuy: noop, onSell: noop, onAgenda: noop, onUndo: noop, onFinishClass: noop, onFinish: noop,
  };
}
