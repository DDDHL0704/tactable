// 战役剧本（故事书）前端用的数据形状。需求见 docs/CAMPAIGN.md。
// 字段是前端先拟的草稿，等后端契约（CONTRACT 新增一节）定下来再对齐；对齐时只改这个文件和样例数据。

import type { CampaignSides, CampaignValue, Seat } from "../api/types";

/** 剧情类文字：原文加可选中文，显示中文、悬停看原文，和内容包其他中文字段一样。 */
export type StoryText = { text: string; textZh?: string | null };

/**
 * 书里的一方：叫法，加上可选的阵营颜色和徽记图（内容包里的资源编号）。
 * 仓库只带通用的科幻军事样式，阵营的“原作味道”靠内容包在这里提供。
 */
export type StorySide = { name: string; nameZh?: string | null; color?: string | null; emblem?: string | null };

/** 一本故事书：两方在书里的名字、任务列表和任务之间的流程。 */
export type Storybook = {
  id: string;
  name: string;
  nameZh?: string | null;
  intro?: StoryText | null;
  sides: Record<Seat, StorySide>;
  /** 背景图（资源编号）：选书卡片和战役星图用。 */
  background?: string | null;
  /** 开场任务。 */
  start: string;
  missions: StoryMission[];
};

export type StoryMission = {
  id: string;
  /** 用内容包里的哪个场景（地图、标记物、部署区）。 */
  scenarioId: string;
  kind: "story" | "side" | "finale";
  /** 主线：按胜方走向下一个任务。 */
  next?: Partial<Record<Seat, string>>;
  /** 打完这一个，由英雄方从这些支线里挑一个先打（可以不挑，直接走主线）。 */
  sideChoices?: string[];
};

/** 挂在场景上的剧本里，前端要展示的部分。触发条件和动作由后端执行，前端只看结果。 */
export type MissionScript = {
  briefing?: StoryText | null;
  objectives?: Partial<Record<Seat, StoryText>>;
};

/** 一条已经揭示的剧情事件：剧情文字和这次自动做了什么。 */
export type StoryEvent = {
  id: string;
  /** 触发时的操作序号，用来判断“新触发的”和撤销。 */
  seq: number;
  title: StoryText;
  text: StoryText;
  /** 自动动作的中文摘要，一条一行，比如“部署 突击兵 ×3 到 北门”。 */
  actions: string[];
  /** 这次触发新公布的目标。 */
  objectives?: Partial<Record<Seat, StoryText>>;
};

/** 平台判断不了、要指挥官方点一下才触发的事件。只发给指挥官方。 */
export type PendingEvent = { id: string; title: StoryText; hint: StoryText };

export type MissionResult = {
  winner: Seat;
  text: StoryText;
  /** 剧本写的奖励，结算时预填进双方资料。 */
  rewards: Record<Seat, CampaignValue[]>;
};

/** 任务房间里的剧本状态（草稿：放在 TableView.story）。英雄方只收到已揭示的部分。 */
export type StoryState = {
  storybookId: string;
  missionId: string;
  /** 第几个任务（从 1 数），简报和旅程上用。 */
  missionNo: number;
  briefing?: StoryText | null;
  /** 当前公开的目标，含后来事件公布的。 */
  objectives: Partial<Record<Seat, StoryText[]>>;
  events: StoryEvent[];
  /** 只有指挥官方有。 */
  pending?: PendingEvent[];
  result?: MissionResult | null;
};

/** 战役存档里和故事书有关的部分（草稿：加在 Campaign 上）。 */
export type CampaignStory = {
  storybookId: string;
  /** 打过的任务，按顺序；和 tasks 一一对应。 */
  played: { missionId: string; winner: Seat | null; status: "settled" | "abandoned" }[];
  /** 下一步能开的任务：主线一个，支线可选时是几个。 */
  next: string[];
  /** 正在打的任务（有进行中的房间时）。 */
  active?: string | null;
};

/** 剧情文字的显示：有中文用中文。 */
export const storyZh = (t: StoryText | null | undefined) => t?.textZh?.trim() || t?.text || "";
/** 悬停提示原文：显示的是中文时才有。 */
export const storyOrig = (t: StoryText | null | undefined) => (t?.textZh?.trim() && t.textZh.trim() !== t.text ? t.text : undefined);

const DIGITS = "零一二三四五六七八九";
/** 1～99 写成中文数字（第三章、第十二回合）；超出范围照写阿拉伯数字。 */
export function cn(n: number): string {
  if (!Number.isInteger(n) || n <= 0 || n >= 100) return String(n);
  if (n < 10) return DIGITS[n];
  const tens = Math.floor(n / 10);
  const ones = n % 10;
  return (tens > 1 ? DIGITS[tens] : "") + "十" + (ones ? DIGITS[ones] : "");
}

/** 一方在这本书里的名字；没有故事书时用战役座位名。 */
export const sideName = (book: Storybook | null | undefined, seat: Seat) =>
  book ? book.sides[seat].nameZh?.trim() || book.sides[seat].name : seat === "p1" ? "指挥官" : "英雄方";

export const bookName = (book: Storybook) => book.nameZh?.trim() || book.name;

/** 剧本奖励加进存档资料，给结算弹窗预填：同名同分组的数值相加，没有的新加一行。 */
export function applyRewards(sides: CampaignSides, rewards: Record<Seat, CampaignValue[]>): CampaignSides {
  const next = structuredClone(sides);
  for (const seat of ["p1", "p2"] as Seat[]) {
    for (const r of rewards[seat] ?? []) {
      const hit = next[seat].values.find((v) => v.name === r.name && (v.group ?? null) === (r.group ?? null));
      if (hit) hit.value += r.value;
      else next[seat].values.push({ ...r });
    }
  }
  return next;
}
