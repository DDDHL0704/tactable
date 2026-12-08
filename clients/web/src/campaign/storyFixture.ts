// 战役剧本的本地样例（#/fixture/story）：没有后端剧本数据时用来调仪式界面。
// 内容全部是原创占位，不对应任何现成游戏。

import type { CampaignSides, MapDef, TableView } from "../api/types";
import { fixturePackage, fixtureView } from "../table/fixture";
import type { CampaignStory, MissionScript, PendingEvent, StoryEvent, Storybook, StoryState } from "./story";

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
);

const t = (text: string) => ({ text });

export const storybooks: Storybook[] = [
  {
    id: "grey-harbor",
    name: "灰港戒严",
    intro: t("灯塔熄了三天，港口封了三天。守备军说在查走私，游击队知道他们在等一艘不挂旗的船。"),
    sides: { p1: { name: "守备军" }, p2: { name: "游击队" } },
    start: "night-dock",
    missions: [
      { id: "night-dock", scenarioId: "night-dock", kind: "story", next: { p1: "broken-bridge", p2: "broken-bridge" }, sideChoices: ["old-store"] },
      { id: "old-store", scenarioId: "old-store", kind: "side" },
      { id: "broken-bridge", scenarioId: "broken-bridge", kind: "story", next: { p1: "lighthouse", p2: "lighthouse" } },
      { id: "lighthouse", scenarioId: "lighthouse", kind: "finale" },
    ],
  },
  {
    id: "north-snowline",
    name: "雪线以北",
    intro: t("测绘队的最后一封电报只有一行坐标。边防营比他们先到了那里。"),
    sides: { p1: { name: "边防营" }, p2: { name: "测绘队" } },
    start: "night-dock",
    missions: [{ id: "night-dock", scenarioId: "night-dock", kind: "story" }],
  },
  {
    id: "mine-seven",
    name: "七号矿井",
    intro: t("矿井停工那天，井下还有十一个人。"),
    sides: { p1: { name: "矿务局" }, p2: { name: "救援组" } },
    start: "broken-bridge",
    missions: [{ id: "broken-bridge", scenarioId: "broken-bridge", kind: "story" }],
  },
];

export const scripts: Record<string, MissionScript> = {
  "night-dock": {
    briefing: t(
      "雾从海面压上来，探照灯照不出十步。守备军封了码头，三号仓里锁着一份船期表——那艘不挂旗的船几点靠岸，全写在上面。游击队得在天亮前摸进去，把它带出来。",
    ),
    objectives: {
      p2: t("拿到终端里的船期表，带着它从西侧撤出地图。"),
      p1: t("第 6 回合结束时游击队还没撤出，或者游击队全部受伤。"),
    },
  },
  "broken-bridge": {
    briefing: t("桥炸了一半。对岸是灯塔，桥下是涨潮的河。"),
    objectives: { p2: t("让两名英雄过桥。"), p1: t("守住桥面到第 5 回合结束。") },
  },
};

export const sampleEvents: StoryEvent[] = [
  {
    id: "alarm",
    seq: 41,
    title: t("警报"),
    text: t("三号仓的门被撬开，探照灯一盏接一盏转了过来。哨塔上有人在喊：西边，西边有人！"),
    actions: ["打开 三号仓的门", "部署 突击兵 ×3 到 北侧哨塔", "威胁值 +2（5 → 7）"],
    objectives: { p1: t("在游击队撤出前击败持有船期表的英雄。") },
  },
];

export const samplePending: PendingEvent[] = [
  { id: "reinforce", title: t("援兵抵达"), hint: t("游击队拿起终端标记时触发") },
  { id: "tide", title: t("涨潮"), hint: t("第 4 回合开始时，如果码头上还有棋子") },
];

export const sampleStory: StoryState = {
  storybookId: "grey-harbor",
  missionId: "night-dock",
  missionNo: 1,
  briefing: scripts["night-dock"].briefing,
  objectives: { p2: [scripts["night-dock"].objectives!.p2!], p1: [scripts["night-dock"].objectives!.p1!] },
  events: sampleEvents,
  pending: samplePending,
  result: {
    winner: "p2",
    text: t("船在黎明前离了港，没靠上灰港的码头。船期表在游击队手里，上面的下一站是一座灯塔。"),
    rewards: {
      p2: [
        { name: "经验", value: 1, group: null },
        { name: "资金", value: 100, group: null },
      ],
      p1: [
        { name: "经验", value: 1, group: null },
        { name: "影响力", value: 1, group: null },
      ],
    },
  },
};

/** 结算前的存档资料，用来演示奖励怎么预填。 */
export const sampleSides: CampaignSides = {
  p1: { values: [{ name: "经验", value: 2, group: null }, { name: "影响力", value: 3, group: null }], items: [] },
  p2: { values: [{ name: "经验", value: 2, group: null }, { name: "资金", value: 250, group: null }], items: [{ name: "医疗包", count: 1, group: null }] },
};

/** 打到第三个任务时的战役进程。 */
export const sampleCampaignStory: CampaignStory = {
  storybookId: "grey-harbor",
  played: [
    { missionId: "night-dock", winner: "p2", status: "settled" },
    { missionId: "old-store", winner: "p1", status: "settled" },
  ],
  next: ["broken-bridge"],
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
    { id: "k2", defId: "t-crate", label: "补给箱", color: "#e8b14a", x: 4, y: 7, faceUp: true, owner: null },
  ],
  log: [],
  campaignId: "fixture",
  campaignTaskStatus: "active",
};
