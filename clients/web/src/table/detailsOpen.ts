// 详情卡开没开。只有玩家自己点开才打开，进房间、刷新和轮到谁行动都不打开。

import { useState } from "react";

const SHUT = -1;

/** opened 是打开时最新一次掷骰的序号，SHUT 是关着。来了更新的掷骰就关上，撤销掉它也不再打开。 */
export const afterRolls = (opened: number, lastRollSeq: number) => (lastRollSeq > opened ? SHUT : opened);

/**
 * 新的掷骰一出来，详情先收起，地图右侧留给骰卡（审计第 6 条）；之后再点棋子、标记物或门就照常打开。
 * 在渲染里算而不是事后改状态：骰卡出来的同一次画面里详情就收了，地图量到的就是收好以后的那块。
 */
export function useDetailsOpen(lastRollSeq: number) {
  const [opened, setOpened] = useState(SHUT);
  const now = afterRolls(opened, lastRollSeq);
  // 收起要当场记下来。只比两个序号的话，掷骰一撤销序号又相等，没人点详情也会弹回来。
  if (now !== opened) setOpened(now);
  return { shut: now === SHUT, open: () => setOpened(lastRollSeq), close: () => setOpened(SHUT) };
}
