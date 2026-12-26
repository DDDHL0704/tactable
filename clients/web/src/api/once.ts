import type { Op, Result } from "./types";

/** 加减一格的按钮：连点三下就是要加三，每一下都发。 */
export const stepping = (op: Op) => op.type === "tracker.adjust" || (op.type === "roll.modify" && op.surgeSpent === undefined);

/**
 * 同一个操作还没回话时再点，不发第二次，拿到的是第一次的结果。服务器回得慢时，第二次会在桌面变了之后才到，被拒绝并弹出看不懂的报错。
 * 断线时没回音的操作，重连核对完才算有结果，这之前也不重发。
 */
export function once(send: (op: Op) => Promise<Result>) {
  const waiting = new Map<string, Promise<Result>>();
  return (op: Op): Promise<Result> => {
    if (stepping(op)) return send(op);
    // requestId 每次点都新生成；自己这一步的推送常比回话先到，seq 已经变了。两样都不算在内。
    const key = JSON.stringify({ ...op, requestId: undefined, seq: undefined });
    const same = waiting.get(key);
    if (same) return same;
    const reply = send(op).finally(() => waiting.delete(key));
    waiting.set(key, reply);
    return reply;
  };
}
