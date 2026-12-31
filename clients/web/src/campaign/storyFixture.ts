// 战役剧本的本地样例（#/fixture/story）：没有后端剧本数据时用来调仪式界面。
// 内容全部是原创占位，不对应任何现成游戏。

import type { CampaignSides, MapDef, TableView, UnitDef } from "../api/types";
import { fixturePackage, fixtureView } from "../table/fixture";
import type { HeroEnd } from "./BridgeEnd";
import type { CampaignStory, Objective, PendingEvent, RewardPreview, StoryEvent, Storybook, StoryState, StoryText } from "./story";

const harbor: MapDef = {
  id: "story-harbor",
  name: "三号仓",
  width: 14,
  height: 9,
  terrain: [
    "______........",
    "______........",
    "..##......~~..",
    "..##......~~..",
    "..............",
    "x.....##......",
    "x.....##....##",
    "............##",
    "....~~........",
  ],
  edges: [
    { id: "v:8,1", kind: "wall" },
    { id: "v:8,2", kind: "door", open: false },
    { id: "v:8,3", kind: "wall" },
    { id: "h:2,5", kind: "wall" },
    { id: "h:3,5", kind: "wall" },
  ],
};
const bridge: MapDef = {
  id: "story-bridge",
  name: "断桥",
  width: 16,
  height: 7,
  terrain: [
    "xxxxxx....xxxxxx",
    "......~~~~......",
    "................",
    "....##....##....",
    "................",
    "......~~~~......",
    "xxxxxx....xxxxxx",
  ],
  edges: [],
};

/** 样例内容包：沿用桌面样例的单位和骰子，多两张地图和四个场景。 */
export const storyPackage = structuredClone(fixturePackage);
storyPackage.maps.push(harbor, bridge);
storyPackage.scenarios.push(
  { id: "night-dock", name: "码头夜袭", mapId: harbor.id, notes: "游击队从西侧进场，守备军先部署两组。" },
  { id: "old-store", name: "旧仓库的补给", mapId: fixturePackage.maps[0].id },
  { id: "broken-bridge", name: "断桥", mapId: bridge.id },
  { id: "lighthouse", name: "灯塔", mapId: harbor.id },
  { id: "fog-yard", name: "雾中货场", mapId: harbor.id },
);

/** 星图候选很多时的样例：一口气翻出十几个支线（名字有长有短）。 */
const extraSides = ["盐仓暗哨", "渔市的口信", "废弃船坞", "信号塔维修", "冷库里的箱子", "码头工会", "把潮汐闸门的钥匙送回去", "货轮残骸", "旧海关档案", "缆车站", "鱼罐头厂", "防波堤夜巡", "排水渠", "修船厂的车床", "缉私艇", "钟楼"].map(
  (name, i) => ({ id: `side-${i + 1}`, name, mapId: harbor.id }),
);
storyPackage.scenarios.push(...extraSides);

/** 任务牌的样例：第一段带小标题的几行会摆到选关的候选上，第二段是由头。奖励一张是牌、一张是盟友，能点开看。 */
storyPackage.cards.push(
  { id: "r-hook", name: "旧船钩", deck: "reward", textZh: "船钩敲得弯门闩。撬门时多掷一颗骰子。" },
  { id: "a-pilot", name: "领航员", deck: "deployment", textZh: "认得每一条水道。相邻的友军移动时多走 1 格。" },
  { id: "m-broken-bridge", name: "断桥", deck: "mission", rewardUnitDefId: "a-pilot", textZh: "地点\u3000断桥。\n剧情任务「断桥」。\n奖励\u3000盟友「领航员」。\n\n桥断在正中间，两头都有人守着。船期表上写的那艘船，今晚就从桥底下过。" },
  { id: "m-lighthouse", name: "灯塔", deck: "mission", rewardCardDefId: "r-hook", rewardUnitDefId: "a-pilot", textZh: "地点\u3000灯塔。\n终局任务「灯塔」。\n奖励\u3000「旧船钩」奖励牌和盟友「领航员」。\n\n三天没亮的灯，今晚得有人上去点。守塔的人换了，新来的不认得旧船。" },
  { id: "m-old-store", name: "旧仓库的补给", deck: "mission", rewardCardDefId: "r-hook", textZh: "地点\u3000灰港 · 仓库区。\n英雄\u3000码头工。\n支线任务「旧仓库的补给」。\n奖励\u3000「旧船钩」奖励牌。\n\n仓库的封条是新的，锁却是旧的。码头工认得那把锁，三年前是他亲手换上去的，钥匙一直没人来要。" },
  { id: "m-fog-yard", name: "雾中货场", deck: "mission", rewardUnitDefId: "a-pilot", textZh: "地点\u3000灰港 · 货场。\n支线任务「雾中货场」。\n奖励\u3000盟友「领航员」。\n\n雾里有人在挪箱子，挪了一夜。天亮以后少了十二只，谁也说不清是哪十二只，只有领航员在账本上画了个圈，托人把那一页捎了出来。" },
  { id: "m-night-dock", name: "码头夜袭", deck: "mission", textZh: "地点\u3000灰港 · 三号仓。\n开局任务「码头夜袭」。\n\n雾从海面压上来，探照灯照不出十步。船期表就锁在三号仓里，天亮前得有人摸进去，把它带出来。" },
);

/** 选英雄的样例：两个出处的英雄（有疲劳值的才算英雄），没标出处的放最后。 */
const hero = (id: string, name: string, source?: string) => ({
  id, name, source, side: "p2" as const, figures: 1, size: { w: 1, h: 1 }, health: 10, strain: 4, speed: 5,
  defense: ["def-agile"], attack: { type: "ranged" as const, dice: ["atk-precise"] }, cost: 0,
});
storyPackage.units.push(
  hero("h-docker", "码头工", "灰港基础盒"),
  hero("h-pilot", "领航员", "雾港扩展"),
  hero("h-medic", "随船医生", "灰港基础盒"),
  hero("h-keeper", "守夜人", "雾港扩展"),
  hero("h-runner", "信使", "灰港基础盒"),
  hero("h-stray", "流浪的水手"),
  // 奖励里的盟友：没有疲劳值，不进选英雄。
  { ...hero("a-pilot", "领航员"), strain: undefined, cardId: "a-pilot" },
);

const t = (text: string) => ({ text });

export const storybooks: Storybook[] = [
  {
    id: "grey-harbor",
    name: "灰港戒严",
    source: "灰港基础盒",
    intro: t("灯塔熄了三天，港口也封了三天。说是在查走私，其实谁都知道，大家在等一艘不挂旗的船。"),
    sides: { p1: { name: "守备军" }, p2: { name: "游击队" } },
    missions: [
      { id: "night-dock", scenarioId: "night-dock", kind: "intro" },
      { id: "old-store", scenarioId: "old-store", kind: "side" },
      { id: "fog-yard", scenarioId: "fog-yard", kind: "side" },
      { id: "broken-bridge", scenarioId: "broken-bridge", kind: "story" },
      { id: "lighthouse", scenarioId: "lighthouse", kind: "finale" },
      ...extraSides.map((x) => ({ id: x.id, scenarioId: x.id, kind: "side" as const })),
    ],
  },
  {
    id: "north-snowline",
    name: "雪线以北",
    intro: t("测绘队的最后一封电报只有一行坐标。边防营比他们先到了那里。"),
    sides: { p1: { name: "边防营" }, p2: { name: "测绘队" } },
    missions: [{ id: "night-dock", scenarioId: "night-dock", kind: "intro" }],
  },
  {
    id: "mine-seven",
    name: "七号矿井",
    intro: t("矿井停工那天，井下还有十一个人。"),
    sides: { p1: { name: "矿务局" }, p2: { name: "救援组" } },
    missions: [{ id: "broken-bridge", scenarioId: "broken-bridge", kind: "intro" }],
  },
];

const goal = (id: string, seat: "p1" | "p2", text: string): Objective => ({ id, seat, text });

const nightDock: { briefing: StoryText; objectives: Objective[] } = {
  briefing: t(
    "雾从海面压上来，探照灯照不出十步。码头已经封了，三号仓里锁着一份船期表——那艘不挂旗的船几点靠岸，全写在上面。天亮前得有人摸进去，把它带出来。",
  ),
  objectives: [
    goal("take-schedule", "p2", "拿到终端里的船期表，带着它从西侧撤出地图。"),
    goal("hold-dock", "p1", "第 6 回合结束时对方还没撤出，或者对方英雄全部受伤。"),
  ],
};

export const sampleEvents: StoryEvent[] = [
  {
    id: "alarm",
    seq: 41,
    title: t("警报"),
    text: t("三号仓的门被撬开，探照灯一盏接一盏转了过来。哨塔上有人在喊：西边，西边有人！"),
    actions: ["打开 三号仓的门", "部署 突击兵 ×3 到 北侧哨塔", "威胁值 +2（5 → 7）"],
  },
];

/** 警报这一批新公布的目标。 */
export const sampleNewObjectives: Objective[] = [goal("stop-carrier", "p1", "在对方撤出前击败持有船期表的英雄。")];

export const samplePending: PendingEvent[] = [
  { id: "reinforce", title: t("援兵抵达"), hint: t("英雄拿起终端标记时触发") },
  { id: "tide", title: t("涨潮"), hint: t("第 4 回合开始时，如果码头上还有棋子") },
];

/** 结算前的存档资料，用来演示奖励怎么预填。 */
export const sampleSides: CampaignSides = {
  p1: { values: [{ name: "经验", value: 2, group: null }, { name: "影响力", value: 3, group: null }], items: [] },
  p2: { values: [{ name: "经验", value: 2, group: null }, { name: "资金", value: 250, group: null }], items: [{ name: "医疗包", count: 1, group: null }] },
};

/** 结算预填：存档资料加上这一关的奖励，交给结算弹窗。 */
const previewSides: CampaignSides = {
  p1: { values: [{ name: "经验", value: 3, group: null }, { name: "影响力", value: 4, group: null }], items: [] },
  p2: { values: [{ name: "经验", value: 3, group: null }, { name: "资金", value: 350, group: null }], items: [{ name: "医疗包", count: 1, group: null }] },
};

/**
 * 启用整备的存档的结算预填：余额行由服务器记账（带 resource），英雄方领了 2 个补给箱，每箱 50，
 * 这 100 已经算进英雄方的信用点里；“物资箱”这一项金额可改。
 */
export const sampleSettlePreview: RewardPreview = {
  sides: {
    p1: { values: [{ name: "经验", value: 3, group: null }, { name: "影响力", value: 4, group: null, resource: "influence" }], items: [] },
    p2: { values: [{ name: "经验", value: 3, group: null }, { name: "信用点", value: 400, group: null, resource: "credits" }], items: [{ name: "医疗包", count: 1, group: null }] },
  },
  notes: ["游击队选一名英雄拿走船期表（任务物品）。"],
  resourceGrants: [{ id: "supply-crates", resource: "credits", amount: 100, seat: "p2", heroId: null, chooseHero: null, label: "物资箱", editable: true, crateCount: 2 }],
};

/** 头一句只讲谁拿，不写出来；后一句有新东西，写在牌下面。 */
const sampleNotes = ["选一名英雄获得这张奖励牌。", "下一关结束时还没用，就弃掉。"];

export type SamplePay = "hero" | "card" | "later" | "wait" | "full" | "hand" | "settled" | "none" | "failed" | "manual";
/**
 * 结束页的几种账（样例页 pay=…）：hero 选给谁、card 几张选一张、later 现在领还是延后、wait 等对方选、full 分完等确认、
 * hand 结算时手动改过、settled 已结算、none 两边都没有、failed 读不到存档、manual 手动宣布的结局：一张牌、两点经验都要自己定给谁。
 */
export function samplePay(kind: SamplePay, cards: string[], heroes: HeroEnd[], units: UnitDef[]) {
  const [first, second, third] = cards;
  const before: CampaignSides = {
    p1: { values: [{ name: "经验值", value: 2, resource: "xp" }, { name: "影响力", value: 3, resource: "influence" }], items: [] },
    p2: { values: [{ name: "信用点", value: 250, resource: "credits" }, ...heroes.map((h) => ({ name: "经验值", group: h.name, value: 1, resource: "xp" as const, heroId: h.id }))], items: [] },
  };
  const open = kind === "hero" || kind === "manual" || kind === "wait";
  const grants = {
    resourceGrants: [
      { id: "g1", resource: "credits" as const, amount: 100, seat: "p2" as const, label: "任务奖励" },
      { id: "supply-crates", resource: "credits" as const, amount: kind === "hand" ? 150 : 100, seat: "p2" as const, label: "物资箱", editable: true, crateCount: 2 },
      ...heroes.map((h) => ({ id: `xp-${h.id}`, resource: "xp" as const, amount: 1, seat: "p2" as const, heroId: h.id })),
      { id: "g2", resource: "influence" as const, amount: 1, seat: "p1" as const, label: "提前打开通道" },
      { id: "g3", resource: "xp" as const, amount: 1, seat: "p1" as const },
      ...(kind === "manual" ? [{ id: "g4", resource: "xp" as const, amount: 2, seat: "p2" as const, label: "额外奖励", chooseHero: true }] : []),
    ],
    cardGrants: [
      { id: "c1", cardDefId: first, count: 1, seat: "p2" as const, ...(kind === "full" ? { note: sampleNotes[0] } : {}), ...(open ? { chooseHero: true } : { heroId: heroes[0]?.id }) },
      ...(kind === "card" ? [{ id: "c2", cardDefId: second, count: 1, seat: "p2" as const, options: [first, second, third] }] : []),
      ...(kind === "later" || kind === "full" ? [{ id: "c3", cardDefId: second, count: 1, seat: "p2" as const, ...(kind === "later" ? { mayDefer: true } : { deferred: true, note: sampleNotes[1] }) }] : []),
    ],
    ...(kind === "full" ? { agendaDrawGrants: [{ seat: "p1" as const, amount: 1, label: "额外议程牌" }, { seat: "p1" as const, amount: 2, label: "守住了灯塔", optional: true }] } : {}),
    earnedVillainUnitDefIds: units.filter((u) => u.side === "p1").slice(0, 1).map((u) => u.id),
  };
  const paid = (extra: number): CampaignSides => ({
    p1: { ...before.p1, values: before.p1.values.map((v) => ({ ...v, value: v.value + 1 })) },
    p2: { values: before.p2.values.map((v) => ({ ...v, value: v.value + (v.resource === "xp" ? 1 : 100 + grants.resourceGrants[1].amount) })), items: extra ? [{ name: "医疗包", count: extra }] : [] },
  });
  const empty = kind === "none";
  const preview: RewardPreview = { sides: empty ? before : paid(0), ...(empty ? {} : grants), notes: kind === "full" ? [...sampleStory.result!.rewardPreview!.notes!, ...sampleNotes] : null, calculations: empty ? null : [{ text: "英雄方 · 任务奖励「信用点」，每名英雄 50 × 2 = 100。" }, { text: "英雄方 · 物资箱 2 个 × 每箱 50 信用点 = 100。" }, { text: "指挥官方 · 任务奖励「影响力」，固定 1。" }] };
  const settled = kind === "hand" || kind === "settled";
  const options = kind === "hero" ? heroes.map((h) => ({ id: `hero:${h.id}`, label: h.name })) : kind === "card" ? [first, second, third].map((id) => ({ id: `card:${id}`, label: id })) : kind === "later" ? [{ id: "accept", label: "现在领取" }, { id: "defer", label: "延后到下次任务结算" }] : null;
  return { before, after: settled ? paid(kind === "hand" ? 1 : 0) : null, preview, settled, options, prizeId: kind === "hero" ? first : kind === "later" ? second : null };
}

export const sampleStory: StoryState = {
  storybookId: "grey-harbor",
  missionId: "night-dock",
  missionNo: 1,
  opening: t("第一夜，雾比往常来得早。"),
  briefing: nightDock.briefing,
  objectives: nightDock.objectives,
  events: sampleEvents,
  doors: [],
  pending: samplePending,
  setupNotes: ["北侧哨塔只放得下两名突击兵，第三名放在哨塔旁边的空格。"],
  script: {
    setup: { instructions: t("把两个终端标记暗面朝上，随机放在三号仓里的两个红点上。") },
    results: [
      { id: "escaped", winner: "p2", story: t("船在黎明前离了港。"), rewards: [{ seat: "p2", kind: "value", name: "经验", amount: 1, unit: "eachHero" }] },
      { id: "held", winner: "p1", story: t("天亮了，码头还封着。"), rewards: [{ seat: "p1", kind: "value", name: "影响力", amount: 1 }] },
    ],
  },
  result: {
    id: "escaped",
    winner: "p2",
    story: t("船在黎明前离了港，没靠上灰港的码头。船期表已经被带走，上面的下一站是一座灯塔。"),
    epilogue: t("三天后，灯塔重新亮了。亮的不是灯，是火。"),
    after: t("下一任务前，游击队可以花信用点换装备。"),
    rewardPreview: { sides: previewSides, notes: ["游击队选一名英雄拿走船期表（任务物品）。"] },
  },
};

/** 打到第三个任务时的战役进程。 */
export const sampleCampaignStory: CampaignStory = {
  storybookId: "grey-harbor",
  active: null,
  played: [
    { missionId: "night-dock", winner: "p2", status: "settled" },
    { missionId: "old-store", winner: "p1", status: "settled" },
  ],
  next: ["broken-bridge"],
  seats: { p1: true, p2: true },
  you: "p1",
  packageVersion: 1,
  heroes: [],
};

/** 打完第一关、轮到英雄方从两个支线里选的时候。 */
export const sampleChoiceStory: CampaignStory = {
  ...sampleCampaignStory,
  played: [{ missionId: "night-dock", winner: "p2", status: "settled" }],
  next: ["old-store", "fog-yard"],
  choicesBy: "p2",
};

/** 主线两选一：服务器给这两关标上任务牌的那本书。 */
export const linkedBook: Storybook = {
  ...storybooks[0],
  missions: storybooks[0].missions.map((m) => ({ ...m, cardDefId: ({ "broken-bridge": "m-broken-bridge", lighthouse: "m-lighthouse" } as Record<string, string>)[m.id] })),
};

/** 打完第一关、当场要定下一关的时候：英雄方收到选项，指挥官方只知道在等。 */
export const reserveEffect = {
  prompt: "请选择要插入的任务，或跳过",
  options: [
    { id: "mission:broken-bridge", label: "断桥" },
    { id: "mission:lighthouse", label: "灯塔" },
    { id: "skip", label: "跳过" },
  ],
};
export const sampleReserveStory = (you: "p1" | "p2"): CampaignStory => ({
  ...sampleChoiceStory,
  you,
  next: [],
  choicesBy: null,
  choice: you === "p2" ? { id: "reserve:4:next", kind: "campaign.preparation", optionCount: 3, ...reserveEffect } : { optionCount: 3 },
  waitingFor: you === "p2" ? null : "p2",
});

/** 指挥官方买过一张支线议程：三选一里多出来的那关，打别的支线对方就拿到「火力压制」。 */
export const samplePlot = {
  card: { id: "a-light", name: "灯塔换岗", deck: "agenda", textZh: "地点\u3000灯塔。\n支线任务「盐仓暗哨」。\n奖励\u3000「火力压制」。\n\n守塔的人昨晚换了。新来的不看海，只看路。", preparation: { agendaKind: "sideMission" as const, missionId: "side-1", otherSideMissionRewardCardDefId: "c-cover" } },
  owned: { id: "o-light", cardDefId: "a-light", seat: "p1" as const, source: "purchase" as const, visibility: "all" as const },
};
export const samplePlotStory: CampaignStory = { ...sampleChoiceStory, next: [...sampleChoiceStory.next, "side-1"], agendaSideMissionIds: ["side-1"] };

/** 打完第一关、一下子能选十八个支线的时候（星图一列排不开）。 */
export const sampleCrowdedStory: CampaignStory = {
  ...sampleChoiceStory,
  next: ["old-store", "fog-yard", ...extraSides.map((x) => x.id)],
};

const spots: Record<string, [number, number]> = { f1: [9, 1], f2: [10, 1], f3: [12, 3], f4: [11, 5], f5: [1, 4], f6: [2, 7], f7: [3, 6] };

/** 战役任务房间的桌面：座位名、计数器换成战役预设，地图换成三号仓。 */
export const storyView: TableView = {
  ...structuredClone(fixtureView),
  mode: "campaign",
  scenarioId: "night-dock",
  name: "灰港戒严 · 码头夜袭",
  round: 3,
  initiative: "p2",
  map: harbor,
  seats: {
    p1: { label: "指挥官", playerId: "me", nickname: "我", connected: true },
    p2: { label: "英雄方", playerId: "friend", nickname: "朋友", connected: true },
  },
  trackers: [
    { id: "threat", name: "威胁值", owner: "p1", value: 7 },
    { id: "threat-level", name: "威胁等级", owner: "p1", value: 2 },
  ],
  // 样例棋子按三号仓地图重新摆（14×9）。
  figures: fixtureView.figures.map((f) => {
    const [x, y] = spots[f.id] ?? [null, null];
    return { ...f, x, y };
  }),
  tokens: [
    { id: "k1", defId: "t-terminal", label: "终端", color: "#4fc1c9", x: 11, y: 2, faceUp: true, owner: null },
    { id: "k2", defId: "t-crate", label: "物资箱", color: "#e8b14a", x: 4, y: 7, faceUp: true, owner: null },
  ],
  log: [],
  campaignId: "fixture",
  campaignTaskStatus: "active",
};
