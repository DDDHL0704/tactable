import { useEffect, useState } from "react";
import { api } from "../api/rest";

/**
 * 房外待选（#672）：故事书任务里轮到本人选择、人却不在房间里时，存档入口写“回房选择”。
 * 后端按存档绑定的座位只返回本席正在等的那些（存档编号和房间编号），没有就是空数组；
 * 选择可能在同一个桌面序号里结束或交给另一席，所以每次都以最新读到的为准。
 */
export type ActiveChoice = { campaignId: string; roomId: string };

/** 这个存档现在的任务房间是不是在等本人选择：房间编号也要对上，旧房间的结果不算。 */
export const choosingIn = (list: ActiveChoice[] | null, campaignId: string, activeRoomId: string | null) =>
  activeRoomId !== null && Boolean(list?.some((c) => c.campaignId === campaignId && c.roomId === activeRoomId));

/** 大厅停留时多久再读一次；读的只是本人绑定的几个存档，很轻。 */
const LOBBY_POLL_MS = 20_000;

/**
 * 大厅用：进入时读一次，切回窗口、页面重新可见时再读，停留时每 20 秒读一次（页面藏着时不读）。
 * 读失败就留着上一份，下一次再读。
 */
export function useActiveChoices() {
  const [list, setList] = useState<ActiveChoice[] | null>(null);
  useEffect(() => {
    let live = true;
    const read = () => {
      if (document.hidden) return;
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
