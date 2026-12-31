// 撤到任意一步（指挥官方提的）：挑哪一步、桌面变了怎么办、怎么发，战报里的“撤到这里”和顶上的“撤销”共用这一份。
import { useEffect, useLayoutEffect, useRef, useState } from "react";
import type { Op, Result, Seat, TableView } from "../api/types";
import { logBatches } from "./logBatches";

/** 看过的那一步已经不是现在能撤的：不算出错，换成最新的给人再看一眼。 */
export const STALE_UNDO: ReadonlySet<string> = new Set(["staleUndoTarget", "staleSeq"]);

/**
 * 点了先把会撤掉的几步划掉给人看，再点一次才发，对方只答一次。
 * 看着的时候桌面又走了一步，或者服务器说对不上了：划线跟着最新的清单走，提示一句，看过再确认，不会顺手撤掉没看过的。
 */
export function useUndoCut(view: TableView, undo?: (op: Op) => Promise<Result>) {
  const points = (undo && view.undoPoints) || [];
  const canCut = Boolean(view.you && points.length && !view.undoRequest);
  const [cut, setCut] = useState<{ id: string; seq: number; refused?: boolean } | null>(null);
  const [sending, setSending] = useState(false);
  const at = cut && canCut ? points.findIndex((t) => t.id === cut.id) : -1;
  return {
    points,
    canCut,
    /** 挑着的那一步。 */
    id: cut?.id,
    /** 一共要撤几步，挑的那一步已经撤不了就是 0。 */
    count: at + 1,
    /** 从这个步号起都要撤。 */
    from: at >= 0 ? points[at].seq : undefined,
    // 自己这一次撤成了，推送常比回话先到，不算变化。
    stale: cut !== null && !sending && (cut.refused === true || cut.seq !== view.seq),
    sending,
    pick: (id: string) => setCut({ id, seq: view.seq }),
    drop: () => setCut(null),
    send: async () => {
      setSending(true);
      const r = await undo!({ type: "undo", undoTargetId: cut!.id, seq: cut!.seq });
      setSending(false);
      setCut(!r.ok && STALE_UNDO.has(r.code ?? "") ? { ...cut!, refused: true } : null);
    },
  };
}
export type UndoCut = ReturnType<typeof useUndoCut>;

/** 挑好以后的那一排：撤几步、算了；桌面变了先重新确认。 */
export function CutBar({ cut }: { cut: UndoCut }) {
  if (!cut.id || !cut.canCut || (!cut.count && !cut.stale)) return null;
  return (
    <div className="log-cut">
      {cut.stale && <p className="undo-changed">{cut.count ? "桌面刚有变化，划掉的是现在会撤的几步。" : "桌面刚有变化，这一步撤不了了，重新点一步。"}</p>}
      {cut.count > 0 &&
        (cut.stale ? (
          <button onClick={() => cut.pick(cut.id!)}>重新确认</button>
        ) : (
          <button className="danger" disabled={cut.sending} onClick={() => void cut.send()}>
            {cut.count === 1 ? "撤这一步" : `撤掉这 ${cut.count} 步`}
          </button>
        ))}
      <button onClick={cut.drop}>算了</button>
    </div>
  );
}

export type UndoStep = { id: string; seq: number; seat?: Seat; /** 战报收起时的那几句。本席看不到、或者已经滚出战报的一步没有字，只写步号。 */ lines: string[] };

/** 能撤的每一步，和战报一样旧的在上、新的在下。一步引出的剧情和结算会一起退回，都算在这一步里。 */
export function undoSteps(view: TableView): UndoStep[] {
  const said = new Map<number, string[]>();
  for (const b of logBatches(view.log, view.rolls)) if (!b.undone) said.set(b.lines[0].seq, [...(said.get(b.lines[0].seq) ?? []), ...b.summary]);
  return (view.undoPoints ?? []).map((p) => ({ ...p, lines: said.get(p.seq) ?? [] })).reverse();
}

/**
 * 顶上的撤销：点开先列最近几步，已经划好最后一步，直接确认就撤这一步；点更早的一步，从那一步起都划掉。
 * hold：正有一步没走完，先不给点。
 */
export function UndoButton({ view, undo, hold }: { view: TableView; undo: (op: Op) => Promise<Result>; hold?: boolean }) {
  const cut = useUndoCut(view, undo);
  const open = cut.id !== undefined && cut.canCut;
  // 对方正在答、撤光了、任务结算了，清单跟着收起，等能撤了也不自己再弹出来。
  useEffect(() => {
    if (!cut.canCut) cut.drop();
  }, [cut.canCut]);
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && cut.drop();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open]);
  return (
    <span className="undo-wrap">
      <button
        className={open ? "on" : undefined}
        disabled={!cut.canCut || cut.sending || hold}
        aria-expanded={open}
        title={cut.points.length ? "撤到哪一步都行（双方的都算），对方在座时要对方同意" : "没有可撤销的操作"}
        onClick={() => (open ? cut.drop() : cut.pick(cut.points[0].id))}
      >
        撤销
      </button>
      {open && (
        <div className="undo-pop" role="dialog" aria-label="撤到哪一步">
          <UndoList view={view} cut={cut} />
          <CutBar cut={cut} />
        </div>
      )}
    </span>
  );
}

function UndoList({ view, cut }: { view: TableView; cut: UndoCut }) {
  const steps = undoSteps(view);
  const box = useRef<HTMLOListElement>(null);
  // 一打开就停在最近几步；看着时又多出一步，也翻到它。
  useLayoutEffect(() => {
    box.current!.scrollTop = box.current!.scrollHeight;
  }, [steps.at(-1)?.id]);
  return (
    <ol className="undo-steps" ref={box}>
      {steps.map((s) => (
        <li key={s.id}>
          <button className={["undo-step", s.seat, cut.from !== undefined && s.seq >= cut.from && "cutting"].filter(Boolean).join(" ")} aria-pressed={s.id === cut.id} disabled={cut.sending} onClick={() => cut.pick(s.id)}>
            <span>{s.lines.join("；") || `第 ${s.seq} 步`}</span>
          </button>
        </li>
      ))}
    </ol>
  );
}
