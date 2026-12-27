import { newId } from "../ids";
import type { Op, Result } from "./types";

/** 断线时根本没发出去的操作带这个 code，界面据此在连上后换说法。 */
export const NOT_SENT = "notSent";

/** 断线时没等到回话的操作，不知道服务器做没做。base 是发出时已知的最大桌面序号。 */
export type Unsure = { op: Op; base: number; resolve: (r: Result) => void; reject: (e: unknown) => void };

/** 每个操作带一个自己的请求号，断线后凭它问服务器做没做过。连点加减是几个操作，每一下各有各的号。 */
export const withRequestId = (op: Op): Op => (op.requestId ? op : { ...op, requestId: newId() });

/**
 * 重连后把没回音的操作按原顺序、原号重发（契约第 7 节）：做过的、被拒过的，服务器直接给当时的结果，不会再做；
 * 没到过服务器的这次才做。
 *
 * 没到过的只能接在原来的桌面上做，断线期间有人动过就不做，让玩家看过桌面再决定。所以没带序号的补上序号，
 * 桌面对不上时服务器回 staleSeq。连着几步时，前一步做成了桌面就往前走一步，后一步接在它后面；前一步没做成，桌面没动。
 * 自己带了序号的（待选、两人都能点的切换和推进）照原样发。
 *
 * known 是自己已确认生效的最大序号，可能比 base 新。返回途中又断线、还没有结果的那些，下次重连接着发。
 */
export async function resend(list: Unsure[], known: number, send: (op: Op) => Promise<Result>, connected: () => boolean): Promise<Unsure[]> {
  let seq = Math.max(list[0]?.base ?? -1, known);
  for (const [i, u] of list.entries()) {
    try {
      const r = await send(u.op.seq === undefined ? { ...u.op, seq } : u.op);
      if (r.ok && r.seq != null) seq = Math.max(seq, r.seq);
      u.resolve(r.code === "staleSeq" ? { ...r, error: "断线时这步没有生效，桌面已经有变化，看一眼再重做" } : r);
    } catch (e) {
      if (!connected()) return list.slice(i).map((x) => ({ ...x, base: seq }));
      u.reject(e);
    }
  }
  return [];
}
