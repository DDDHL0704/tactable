// 指挥舱正上方那一句：轮到谁、现在该做什么。桌面上只有这里说，从上往下判断，对上一条就停。

import { otherSeat, type Seat, type TableView } from "../api/types";
import { leadOf } from "./awaiting";

export type Headline = {
  /** 说的是哪一方；轮末结算这类谁都不用动的时候是 null。 */
  seat: Seat | null;
  /** 等我动手。 */
  mine: boolean;
  who: string;
  act?: string;
  /** 这一句说的是再做一步就赢，两席都要一眼看见。 */
  win?: boolean;
};

/** 桌面这会儿停在哪一步，由牌桌告诉：正在行动的棋子，图上正等我点什么，亮着哪些格子和目标。 */
export type Doing = {
  figure: string | null;
  /** 选目标、挑落点这类要在图上点的，原话写在第二行。 */
  prompt: string | null;
  /** 正等我给谁挑上场的格子。 */
  placing?: string;
  /** 已经走到撤离口这类地方，再花移动点就成的那一步。 */
  step?: string | null;
  /** 人已经站在撤离口这类地方，再补几点移动就能互动；补不上时没有。 */
  short?: number;
  /** 手里有移动点，亮着的格子点了就走。 */
  walk: boolean;
  /** 还没花行动，淡淡标出来的是花了以后能走到的。 */
  peek: boolean;
  /** 有打得到的目标，脚下描了圈。 */
  hit: string | null;
  actionsLeft: number;
  /** 正在行动的那枚再做一步就赢的那句，两席都写。 */
  win?: string | null;
  /** 对方还在看哪一段演出，等着的时候写出来。 */
  watching?: string | null;
};

const actLine = (d: Doing) => {
  if (d.prompt) return d.prompt;
  if (d.win) return d.win;
  // 差的就是这一步，压过“接着走”：停在入口上看不出还没算撤离。
  if (d.step) return d.step;
  // 人已经到了，别再叫他“点要去的格子”，走开就白站了。只说补了能做什么，不催：也可能是在等队友。
  if (d.short) return d.hit ? `点${d.hit}开火，或补 ${d.short} 点移动按“互动”` : `补 ${d.short} 点移动，就能按“互动”`;
  if (d.walk) return d.hit ? `点发光的格子移动，或点${d.hit}开火` : "点发光的格子移动";
  if (d.peek) return d.hit ? `点${d.hit}开火，或先点移动` : "先点移动，再点要去的格子";
  if (d.hit) return `点${d.hit}开火`;
  return d.actionsLeft > 0 ? undefined : "行动用完了";
};

/** 对方那边：还在看哪一段；看完了就写谁在动，还能动几下，心里有数什么时候轮到自己。 */
const theirs = (d: Doing) => d.win ?? d.watching ?? (d.figure ? `${d.figure} 正在行动${d.actionsLeft > 0 ? `，还剩 ${d.actionsLeft} 个行动` : ""}` : undefined);

/** 座位还没坐满、自己又没坐下时由底座给座位按钮，这里只写一句。 */
export function headlineOf(view: TableView, name: (s: Seat) => string, doing: Doing): Headline {
  const you = view.you;
  const asked = view.undoRequest;
  if (asked) {
    const other = otherSeat(asked.requester);
    if (you === asked.requester) return { seat: other, mine: false, who: `等${name(other)}答复撤销请求` };
    return { seat: asked.requester, mine: you !== null, who: `${name(asked.requester)}想撤销${(asked.steps ?? 1) > 1 ? ` ${asked.steps} 步` : "一步"}` };
  }
  if (view.campaignTaskStatus === "settled") return { seat: null, mine: false, who: "任务已结算" };
  const lead = leadOf(view, name);
  const choice = view.action?.choice;
  if (choice && lead) {
    const p = choice.id ? choice.placement : null;
    // 问话里本来就写着第几枚的，照原话；没有问话才自己数。
    const nth = p && p.total > 1 ? `${p.figureLabel}，第 ${p.selectedCells.length + 1}/${p.total} 个` : undefined;
    if (lead.mine && doing.placing) return { seat: lead.who, mine: true, who: `摆放 ${doing.placing}`, act: "点亮着的格子" };
    return { seat: lead.who, mine: lead.mine, who: lead.text, act: lead.mine ? (doing.prompt ?? nth) : theirs(doing) };
  }
  if (view.story?.result) return { seat: null, mine: false, who: "任务结束" };
  if (view.statusStarting) return { seat: null, mine: false, who: "正在结算这一轮" };
  if (view.statusEnding) return { seat: null, mine: false, who: "正在换轮" };
  if (view.activation && lead) {
    if (lead.mine) return { seat: lead.who, mine: true, who: doing.figure ? `轮到你：${doing.figure}` : "轮到你", act: doing.figure || doing.prompt ? actLine(doing) : "选下一个行动的", ...(doing.win && !doing.prompt && { win: true }) };
    return { seat: lead.who, mine: false, who: lead.text, act: theirs(doing), ...(doing.win && { win: true }) };
  }
  if (lead?.start && lead.mine) return { seat: lead.who, mine: true, who: "轮到你", act: doing.prompt ?? (you === "p1" ? "选一组开始行动" : "选一名英雄开始行动") };
  if (lead) return { seat: lead.who, mine: lead.mine, who: lead.text, act: (lead.mine ? doing.prompt : doing.watching) ?? undefined };
  // 还没人上图时没有轮次可说；上了图又谁都不能激活，就是这一轮走完了。
  return view.figures.some((f) => f.x !== null && !f.defeated) ? { seat: you, mine: you === "p1", who: "本轮都激活完了" } : { seat: null, mine: false, who: "准备开局" };
}
