// 战报这一行说的是什么、说的是哪张骰卡。服务器标了就按标的；旧存档里的行没有标，才从文字里认。

import type { LogEntry, Roll } from "../api/types";

type Kind = NonNullable<LogEntry["kind"]>;

const OLD: Record<Kind, RegExp> = {
  // 「A 攻击 B，命中，造成 2 点伤害。……」（徒手攻击同样），用武器时是「A 用「武器」攻击 B，……」。
  "attack.result": /^[^\s。][^。]*(?: |」)(徒手)?攻击 [^。]+，(命中|未命中)/,
  "attack.primary": /受到 \d+ 点攻击伤害$/,
  "check.result": /检定(「.+」)?(.*累计 \d+\/\d+|得到 \d+\/\d+ 点|取得 \d+ 点，所需 \d+ 点)/,
  // 前面带着座位名，如“红方 撤销第 3 步”。
  undo: /(^| )撤销第 \d+ 步$/,
  "round.start": /进入第 \d+ 回合/,
  "round.status": /进入状态阶段/,
  "story.trigger": /触发剧情「/,
  "agenda.reveal": /公开议程「/,
  "score.tie": /^同分/,
  "activation.reselect": /改由.+行动$/,
};

export const isKind = (l: LogEntry, kind: Kind): boolean => (l.kind ? l.kind === kind : OLD[kind].test(l.text));

/** 这一行撤掉的是第几步；不是撤销就没有。 */
export function undoneSeq(l: LogEntry): number | null {
  if (!isKind(l, "undo")) return null;
  const old = /撤销第 (\d+) 步$/.exec(l.text)?.[1];
  return l.undoneSeq ?? (old ? Number(old) : null);
}

/**
 * 这次掷骰以后换过轮，或者进了状态阶段。最后一次攻击用完行动时，服务器在同一个操作里结束激活、换阶段，序号和掷骰相同，
 * 所以同一步里看先后：写在这次结论后面的才算，换完轮再掷的留着。战报里没写是哪张骰卡的按序号。
 */
export function roundTurned(r: Pick<Roll, "id" | "seq">, log: LogEntry[]): boolean {
  const live = log.filter((l) => !l.undone);
  const own = live.findIndex((l) => l.rollId === r.id && !isKind(l, "attack.primary"));
  return (own < 0 ? live.filter((l) => l.seq >= r.seq) : live.slice(own + 1)).some((l) => isKind(l, "round.start") || isKind(l, "round.status"));
}
