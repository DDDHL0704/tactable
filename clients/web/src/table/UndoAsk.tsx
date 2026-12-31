// 两边都有人时撤销要对方点头：一边看到“等谁同意”，另一边看到要撤的是哪一步，点同意或不同意。
import { useState } from "react";
import type { Op, Seat, TableView } from "../api/types";

/** what 是要撤的那一步，只有请求还在时才有。 */
export type UndoTalk = { kind: "answer" | "wait" | "declined" | "expired"; id: string; what?: string };

/** 现在该说哪一句。要撤的那一步，本席日志里找得到就用日志的说法，找不到用服务器给的。同一句服务器多写了退回什么，就换成它那句。 */
export function undoTalk(view: TableView, summary: string[] | null): UndoTalk | null {
  const r = view.undoRequest;
  if (r && view.you) return { kind: r.requester === view.you ? "wait" : "answer", id: r.requestId, what: summary?.length ? summary.map((s) => (r.summary.startsWith(s) ? r.summary : s)).join("；") : r.summary };
  const done = view.undoResult;
  // 同意了桌面自己会退回去，收回是自己点的，都不用再说。
  if (done?.status !== "declined" && done?.status !== "expired") return null;
  // 自己接着走了一步，请求跟着作废，也不用说。
  if (done.status === "expired" && view.log.at(-1)?.seat === view.you) return null;
  return { kind: done.status, id: done.requestId };
}

export function UndoAsk({ talk, seat, name, send }: { talk: UndoTalk | null; seat: Seat; name: string; send: (op: Op) => Promise<unknown> }) {
  const [sending, setSending] = useState(false);
  const [closed, setClosed] = useState("");
  if (!talk || closed === `${talk.kind}:${talk.id}`) return null;
  const go = async (op: Op) => {
    setSending(true);
    await send({ ...op, undoRequestId: talk.id });
    setSending(false);
  };
  if (talk.kind === "declined" || talk.kind === "expired")
    return (
      <div className="undo-ask" role="status">
        <p>{talk.kind === "declined" ? `${name}没同意撤销` : "桌面又变了，刚才的撤销没撤成"}</p>
        <button onClick={() => setClosed(`${talk.kind}:${talk.id}`)}>知道了</button>
      </div>
    );
  return (
    <div className={`undo-ask ${talk.kind === "answer" ? seat : ""}`} role={talk.kind === "answer" ? "alertdialog" : "status"} aria-label="撤销请求">
      <p>
        <strong>{talk.kind === "answer" ? `${name}想撤销` : `等${name}答复撤销请求`}</strong>
        <span>{talk.what}</span>
      </p>
      {talk.kind === "answer" ? (
        <>
          <button className="primary" disabled={sending} onClick={() => void go({ type: "undo.answer", accept: true })}>
            同意
          </button>
          <button disabled={sending} onClick={() => void go({ type: "undo.answer", accept: false })}>
            不同意
          </button>
        </>
      ) : (
        <button disabled={sending} onClick={() => void go({ type: "undo.cancel" })}>
          收回
        </button>
      )}
    </div>
  );
}
