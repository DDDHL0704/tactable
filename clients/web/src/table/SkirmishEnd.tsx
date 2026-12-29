import { useState } from "react";
import { api } from "../api/rest";
import { otherSeat, type Seat, type TableView } from "../api/types";
import { isKind } from "./logKind";

const SEATS: Seat[] = ["p1", "p2"];

/**
 * 遭遇战结局（#889 判胜）：谁赢、怎么赢的、双方各多少分、各击败了对方几组，下面是看棋盘和再来一局。
 * 盖在棋盘上，点“看棋盘”收起；状态条上的“某方获胜”能再打开。撤销会把结果撤回，这块跟着消失。
 */
export function SkirmishEnd({ view, goal, onClose }: { view: TableView; goal: number; onClose: () => void }) {
  const result = view.skirmishResult!;
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const score = (s: Seat) => view.trackers.find((t) => t.id === `vp-${s}`)?.value ?? 0;
  const bonus = (s: Seat) => view.trackers.filter((t) => t.bonus && t.owner === s).reduce((n, t) => n + t.value, 0);
  // 击败的对方部署组：组里棋子全被击败才算；同伴不是部署牌，服务器不给分也不算击败费用，这里也不数。
  const defeated = new Set(view.figures.filter((f) => f.defeated).map((f) => f.id));
  const beaten = (s: Seat) => view.groups.filter((g) => g.owner === otherSeat(s) && !g.seatCompanion && !g.companionOfFigureId && g.figureIds.length > 0 && g.figureIds.every((id) => defeated.has(id)));
  // 同分时服务器在日志里写比较依据，有就照抄这句，比笼统的“胜利分领先”准。
  const tie = [...view.log].reverse().find((l) => !l.undone && isKind(l, "score.tie"))?.text;
  const why = result.reason === "elimination" ? "对方棋子全部被击败" : (tie ?? `胜利分先到 ${goal} 且领先`);

  // 再来一局：同一个任务开新房，名字和开场方式照旧。对手已经先开了（同名、结局之后才有动静、只坐着我们俩）就直接进那间，免得两人各开一间。
  const again = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const endAt = Date.parse(view.log.at(-1)?.at ?? "");
      const us = new Set(SEATS.map((s) => view.seats[s].playerId).filter(Boolean));
      const open = (await api.rooms()).find(
        (r) =>
          r.roomId !== view.roomId &&
          r.name === view.name &&
          r.mode === "skirmish" &&
          r.packageId === view.packageId &&
          Date.parse(r.updatedAt) >= endAt &&
          SEATS.every((s) => !r.seats[s].playerId || us.has(r.seats[s].playerId)),
      );
      const id = open?.roomId ?? (await api.createRoom({ name: view.name, mode: "skirmish", packageId: view.packageId, scenarioId: view.scenarioId, ...(view.freeSetup ? { freeSetup: true } : {}) })).roomId;
      // 还是这两个人、这个任务：新房间里直接坐回原来那边，简报刚看过也不再弹。
      if (view.you) sessionStorage.setItem(`table-seat:${id}`, view.you);
      localStorage.setItem(`story-brief:${id}:${view.scenarioId}`, "1");
      location.hash = `#/room/${encodeURIComponent(id)}`;
    } catch (e) {
      setFailure(e instanceof Error ? e.message : String(e));
      setBusy(false);
    }
  };

  return (
    <div className="skirmish-end">
      <section className={`end-card ${result.winner}`} role="dialog" aria-label={`${view.seats[result.winner].label}获胜`}>
        <h2>{view.seats[result.winner].label}获胜</h2>
        <p className="end-why">
          {why} · 打到第 {view.round} 回合
        </p>
        <div className="end-score">
          {SEATS.map((s, i) => {
            const extra = bonus(s);
            const total = score(s) + extra;
            const groups = beaten(s);
            // 附着的牌在击败时已经离开那一组，桌面上算不回来，点数只照服务器给的写。
            const cost = result.defeatedCosts?.[s];
            return [
              i === 1 && (
                <span key="colon" className="end-colon">
                  :
                </span>
              ),
              <div key={s} className={`end-side ${s}${s === result.winner ? "" : " lost"}`}>
                <span className="end-name">
                  {view.seats[s].label}
                  {view.seats[s].nickname && <small>{view.seats[s].nickname}</small>}
                </span>
                <b>
                  {score(s)}
                  {extra > 0 && <small>+{extra}</small>}
                </b>
                <i className="end-bar">
                  <i style={{ width: `${Math.min(100, (total / goal) * 100)}%` }} />
                </i>
                <span className="end-beat">{groups.length > 0 ? `击败 ${groups.length} 组${cost === undefined ? "" : ` · ${cost} 点`}` : "\u00a0"}</span>
              </div>,
            ];
          })}
        </div>
        {failure && <p className="error">{failure}</p>}
        <div className="end-actions">
          <button className="ghost" onClick={onClose}>
            看棋盘
          </button>
          {view.you !== null && (
            <button className="primary" disabled={busy} onClick={() => void again()}>
              再来一局
            </button>
          )}
        </div>
      </section>
    </div>
  );
}
