import { useEffect, useReducer, useRef } from "react";
import type { Op, Result, TableView } from "../api/types";
import { Follower } from "./follow";
import { useMotion } from "./skin";

/** 第一份还没量过，先按这么久算。 */
const LEAD = 100;

/** 服务器推来的桌面交给它，从 view 取现在该画的那一份。push 在推送里直接调，不经过 React：同时来两份也各画一次。 */
export function useFollow(first?: TableView) {
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  const motion = useMotion();
  const ref = useRef<Follower | null>(null);
  if (first) ref.current ??= new Follower(first, redraw, undefined, motion, LEAD);
  const push = useRef((view: TableView) => {
    if (ref.current) ref.current.push(view);
    else {
      ref.current = new Follower(view, redraw, undefined, motion, LEAD);
      ref.current.hold("away", document.hidden);
      redraw();
    }
  }).current;
  // 断线后第一份桌面直接摆出来，不补演。
  const link = useRef((online: boolean) => ref.current?.lose("offline", !online)).current;
  useEffect(() => {
    // 切到别的标签页时先攒着，回来再一步步放。
    const away = () => ref.current?.hold("away", document.hidden);
    document.addEventListener("visibilitychange", away);
    return () => {
      document.removeEventListener("visibilitychange", away);
      ref.current?.stop();
    };
  }, []);
  // 重画完的下一帧才算画到屏幕上。
  const play = ref.current?.play ?? null;
  useEffect(() => {
    if (!play) return;
    let id = requestAnimationFrame(() => {
      id = requestAnimationFrame(() => ref.current?.drew(play));
    });
    return () => cancelAnimationFrame(id);
  }, [play]);
  return { follow: ref.current, push, link };
}

/** 桌面还没跟上时不发操作：点的是旧样子，先跳到现在让人看一眼。答复撤销按请求号认，那一句写的就是最新的，照发。 */
export const caughtUp = (follow: Follower | null, send: (op: Op) => Promise<Result>) => (op: Op): Promise<Result> => {
  if (!follow?.behind || op.undoRequestId) return send(op);
  follow.skip();
  return Promise.resolve({ ok: false, error: "桌面刚跟上对方最新的一步，看一眼再点" });
};
