import { useEffect, useState } from "react";
import { api } from "../api/rest";
import type { Campaign } from "../api/types";
import type { Wait } from "../ui/attention";

/**
 * 房外待选（#672）：故事书任务里轮到本人选择、人却不在房间里时，存档入口写“回房选择”。
 * 后端按存档绑定的座位只返回本席正在等的那些（存档编号和房间编号），没有就是空数组；
 * 选择可能在同一个桌面序号里结束或交给另一席，所以每次都以最新读到的为准。
 */
export type ActiveChoice = { campaignId: string; roomId: string };

/** 这个存档现在的任务房间是不是在等本人选择：房间编号也要对上，旧房间的结果不算。 */
export const choosingIn = (list: ActiveChoice[] | null, campaignId: string, activeRoomId: string | null) =>
  activeRoomId !== null && Boolean(list?.some((c) => c.campaignId === campaignId && c.roomId === activeRoomId));

/** 任务简报关掉时记一笔（StoryLayer）：有这一笔就是进过这间房。 */
const briefed = (roomId: string, mission: string) => localStorage.getItem(`story-brief:${roomId}:${mission}`) !== null;

/** 战役页上进任务房间的按钮：没进过（对方开的局）写“进房”，进过的写“回到任务”，正等本人选择写“回房选择”。 */
export const roomEntry = (roomId: string, mission: string | null | undefined, choosing: boolean) =>
  mission && !briefed(roomId, mission) ? "进房" : choosing ? "回房选择" : "回到任务";

/**
 * 战役页现在等我做什么，给标签页标题和提示音用；和页面上写的“等谁”同一套先后。
 * 开房以前的几步算同一件事：自己整备完接着就能开任务，不再响一声。对方开了任务、任务里轮到我选，各算一件。
 */
export function campaignWaits(c: Campaign, prepares: boolean, choosing: boolean): Wait[] {
  const you = c.story?.you;
  if (!c.story || !you) return [];
  const wait = (key: string, text: string): Wait[] => [{ key, text, name: c.name }];
  if (c.activeRoomId) return [...(choosing ? wait("choice", "等你选择") : []), ...wait("room", "任务开始了")];
  const prep = prepares ? c.preparation : null;
  const mine = (seat: "p1" | "p2", text: string) => (you === seat ? wait("next", text) : []);
  if (prep && !prep.setupComplete) return mine("p1", "等你做开局设置");
  if (prep?.sideDeck?.needsChoice && !prep.sideDeck.built) return mine("p2", "等你挑支线");
  if (prep?.status) return prep.status[you] === "inProgress" ? wait("next", "轮到你整备") : [];
  if (c.story.choice?.id) return wait("next", "等你选择");
  // 选关归一方开的，另一方只是等。
  const { next, choicesBy } = c.story;
  return next.length && (!choicesBy || choicesBy === you) ? wait("next", "可以开任务") : [];
}

/** 大厅停留时多久再读一次；读的只是本人绑定的几个存档，很轻。 */
const LOBBY_POLL_MS = 20_000;

/**
 * 大厅用：进入时读一次，切回窗口、页面重新可见时再读，停留时每 20 秒读一次；页面藏着也读，轮到自己要能提醒。
 * 读失败就留着上一份，下一次再读。
 */
export function useActiveChoices() {
  const [list, setList] = useState<ActiveChoice[] | null>(null);
  useEffect(() => {
    let live = true;
    const read = () => {
      api.activeChoices().then(
        (l) => live && setList(l),
        () => {},
      );
    };
    read();
    const timer = setInterval(read, LOBBY_POLL_MS);
    document.addEventListener("visibilitychange", read);
    window.addEventListener("focus", read);
    return () => {
      live = false;
      clearInterval(timer);
      document.removeEventListener("visibilitychange", read);
      window.removeEventListener("focus", read);
    };
  }, []);
  return list;
}
