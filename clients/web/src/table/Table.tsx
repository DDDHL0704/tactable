import { useEffect, useMemo, useRef, useState } from "react";
import type { ConnectionState } from "../api/hub";
import type {
  ContentPackage,
  Figure,
  Measure,
  MeasureTarget,
  Op,
  ReachCell,
  Result,
  Seat,
  TableView,
} from "../api/types";
import { otherSeat } from "../api/types";
import { MapView, type Ping } from "./MapView";

export type TableActions = {
  do: (op: Op) => Promise<Result>;
  takeSeat: (seat: Seat) => Promise<Result>;
  queryReach: (figureId: string, mp: number) => Promise<{ cells: ReachCell[] }>;
  queryMeasure: (from: MeasureTarget, to: MeasureTarget) => Promise<Measure>;
  ping: (x: number, y: number) => void;
};

type Props = {
  view: TableView;
  pkg: ContentPackage;
  actions: TableActions;
  connection: ConnectionState;
  pings: Ping[];
};

export function Table({ view, pkg, actions, connection, pings }: Props) {
  const units = useMemo(() => new Map(pkg.units.map((u) => [u.id, u])), [pkg]);
  const conditions = useMemo(() => new Map(pkg.conditions.map((c) => [c.id, c])), [pkg]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [reach, setReach] = useState<ReachCell[] | null>(null);
  const [measure, setMeasure] = useState<{ to: string; result: Measure } | null>(null);
  const [error, setError] = useState<string | null>(null);

  const selected = view.figures.find((f) => f.id === selectedId) ?? null;
  const activated = useMemo(() => new Set(view.groups.filter((g) => g.activated).map((g) => g.id)), [view.groups]);
  const me: Seat = view.you ?? "p1";
  const foe = otherSeat(me);

  // 状态一变，旧的可达格和测量就可能不对了，清掉让玩家重新查。
  const lastSeq = useRef(view.seq);
  useEffect(() => {
    if (view.seq !== lastSeq.current) {
      lastSeq.current = view.seq;
      setReach(null);
      setMeasure(null);
    }
  }, [view.seq]);

  const run = async (op: Op) => {
    try {
      const r = await actions.do(op);
      if (!r.ok) setError(r.error ?? "操作没有成功");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const select = (id: string | null) => {
    setSelectedId(id);
    setReach(null);
    setMeasure(null);
  };

  const measureTo = async (to: MeasureTarget, label: string) => {
    if (!selected) return;
    try {
      setMeasure({ to: label, result: await actions.queryMeasure({ figureId: selected.id }, to) });
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const showReach = async (f: Figure) => {
    if (reach) return setReach(null);
    const unit = units.get(f.unitDefId);
    try {
      setReach((await actions.queryReach(f.id, unit?.speed ?? 0)).cells);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  return (
    <div className="table">
      <TopBar view={view} me={me} connection={connection} actions={actions} run={run} />
      <SeatPanel view={view} pkg={pkg} seat={me} selectedId={selectedId} onSelect={select} run={run} />
      <main className="board">
        <MapView
          map={view.map}
          figures={view.figures}
          tokens={view.tokens}
          units={units}
          conditions={conditions}
          groupsActivated={activated}
          selectedId={selectedId}
          reach={reach}
          losLines={measure?.result.losLines ?? null}
          pings={pings}
          onSelectFigure={(id, e) => {
            if (id && e.shiftKey && selected && id !== selected.id) {
              const f = view.figures.find((x) => x.id === id);
              void measureTo({ figureId: id }, f ? figureName(f, units) : "目标");
            } else select(id);
          }}
          onCellClick={(x, y, e) => {
            if (e.altKey) actions.ping(x, y);
            else if (e.shiftKey && selected) void measureTo({ x, y }, `(${x},${y})`);
            else select(null);
          }}
          onFigureDrop={(figureId, x, y) => void run({ type: "figure.move", figureId, x, y })}
          onTokenDrop={(tokenId, x, y) => void run({ type: "token.move", tokenId, x, y })}
        />
        {selected && (
          <Inspector
            figure={selected}
            view={view}
            pkg={pkg}
            reachOn={reach !== null}
            measure={measure}
            onReach={() => void showReach(selected)}
            run={run}
          />
        )}
        {error && (
          <div className="toast" role="alert" onClick={() => setError(null)}>
            {error}
          </div>
        )}
      </main>
      <aside className="right">
        <SeatPanel view={view} pkg={pkg} seat={foe} selectedId={selectedId} onSelect={select} run={run} />
        <Log view={view} />
      </aside>
    </div>
  );
}

const figureName = (f: Figure, units: Map<string, { name: string }>) => `${units.get(f.unitDefId)?.name ?? "?"} ${f.label}`;

function TopBar({ view, me, connection, actions, run }: {
  view: TableView;
  me: Seat;
  connection: ConnectionState;
  actions: TableActions;
  run: (op: Op) => Promise<void>;
}) {
  const vp = (s: Seat) => view.trackers.find((t) => t.owner === s && t.id.startsWith("vp"));
  const freeSeats = (["p1", "p2"] as Seat[]).filter((s) => !view.seats[s].playerId);
  return (
    <header className="topbar">
      <span className={`conn ${connection}`} title={connectionText[connection]} />
      <strong>{view.name}</strong>
      <span className="round">第 {view.round} 回合</span>
      <span className={`initiative ${view.initiative}`}>{view.seats[view.initiative].label}先手</span>
      {view.mode === "skirmish" && (
        <span className="score">
          {(["p1", "p2"] as Seat[]).map((s) => {
            const t = vp(s);
            return (
              <span key={s} className={`vp ${s}`}>
                {t ? t.value : "-"}
                {t && s === me && (
                  <span className="steppers">
                    <button onClick={() => void run({ type: "tracker.adjust", trackerId: t.id, delta: -1 })}>−</button>
                    <button onClick={() => void run({ type: "tracker.adjust", trackerId: t.id, delta: 1 })}>+</button>
                  </span>
                )}
              </span>
            );
          })}
        </span>
      )}
      <span className="spacer" />
      {view.you === null &&
        freeSeats.map((s) => (
          <button key={s} className={`seat-btn ${s}`} onClick={() => void actions.takeSeat(s)}>
            坐{view.seats[s].label}
          </button>
        ))}
      {view.you !== null && (
        <>
          <button onClick={() => void run({ type: "undo" })}>撤销</button>
          <button className="primary" onClick={() => void run({ type: "round.end" })}>
            结束回合
          </button>
        </>
      )}
    </header>
  );
}

const connectionText: Record<ConnectionState, string> = {
  connecting: "连接中",
  online: "已连接",
  reconnecting: "重新连接中",
  offline: "已断开",
};

function SeatPanel({ view, pkg, seat, selectedId, onSelect, run }: {
  view: TableView;
  pkg: ContentPackage;
  seat: Seat;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
  run: (op: Op) => Promise<void>;
}) {
  const info = view.seats[seat];
  const groups = view.groups.filter((g) => g.owner === seat);
  const hand = view.zones.find((z) => z.owner === seat && z.kind === "hand");
  const deck = view.zones.find((z) => z.owner === seat && z.kind === "deck");
  const mine = view.you === seat;
  return (
    <aside className={`seat-panel ${seat}`}>
      <div className="seat-head">
        <span className={`seat-dot ${info.connected ? "on" : ""}`} />
        <strong>{info.label}</strong>
        <span className="muted">{info.nickname ?? "空座"}</span>
      </div>
      <ul className="groups">
        {groups.map((g) => {
          const unit = pkg.units.find((u) => u.id === g.unitDefId);
          return (
            <li key={g.id} className={g.activated ? "group activated" : "group"}>
              <button
                className="activate"
                title={g.activated ? "已激活" : "未激活"}
                disabled={!mine}
                onClick={() => void run({ type: "group.setActivated", groupId: g.id, activated: !g.activated })}
              />
              <span className="group-name">{unit?.name ?? g.label}</span>
              <span className="chips">
                {g.figureIds.map((id) => {
                  const f = view.figures.find((x) => x.id === id);
                  if (!f) return null;
                  const hp = unit ? unit.health - f.damage : null;
                  const cls = ["chip", f.defeated && "defeated", f.x === null && !f.defeated && "reserve", selectedId === id && "selected"]
                    .filter(Boolean)
                    .join(" ");
                  return (
                    <button key={id} className={cls} onClick={() => onSelect(id)}>
                      {f.label}
                      {hp !== null && !f.defeated && <small>{hp}</small>}
                    </button>
                  );
                })}
              </span>
            </li>
          );
        })}
      </ul>
      <div className="cards-line muted">
        {hand && <span>手牌 {hand.count}</span>}
        {deck && <span>牌库 {deck.count}</span>}
      </div>
      {mine && hand && hand.cards.length > 0 && (
        <ul className="hand">
          {hand.cards.map((c) => {
            const def = pkg.cards.find((d) => d.id === c.defId);
            return (
              <li key={c.id} className="card" title={def?.text}>
                <span>{def?.name ?? "?"}</span>
                {def?.cost !== undefined && <small>{def.cost}</small>}
              </li>
            );
          })}
        </ul>
      )}
    </aside>
  );
}

function Inspector({ figure, view, pkg, reachOn, measure, onReach, run }: {
  figure: Figure;
  view: TableView;
  pkg: ContentPackage;
  reachOn: boolean;
  measure: { to: string; result: Measure } | null;
  onReach: () => void;
  run: (op: Op) => Promise<void>;
}) {
  const unit = pkg.units.find((u) => u.id === figure.unitDefId);
  const dice = (ids: string[]) =>
    ids.map((id, i) => {
      const d = pkg.dice.find((x) => x.id === id);
      return <span key={i} className="die-dot" style={{ background: d?.color ?? "#888" }} title={d?.name} />;
    });
  const adjust = (patch: Record<string, unknown>) => void run({ type: "figure.adjust", figureId: figure.id, ...patch });
  const hp = unit ? unit.health - figure.damage : null;
  return (
    <section className={`inspector ${figure.owner}`}>
      <header>
        <strong>
          {unit?.name ?? "?"} {figure.label}
        </strong>
        <span className="muted">{view.seats[figure.owner].label}</span>
      </header>
      {unit && (
        <div className="stats">
          <span className="stat hp">
            <button onClick={() => adjust({ damage: 1 })}>−</button>
            <b>{hp}</b>/{unit.health}
            <button onClick={() => adjust({ damage: -1 })}>+</button>
          </span>
          <span className="stat">速度 {unit.speed}</span>
          <span className="stat">
            {unit.attack.type === "melee" ? "近战" : "远程"} {dice(unit.attack.dice)}
          </span>
          <span className="stat">防御 {dice(unit.defense)}</span>
        </div>
      )}
      <div className="conditions">
        {pkg.conditions.map((c) => {
          const on = figure.conditions.includes(c.id);
          return (
            <button
              key={c.id}
              className={on ? "cond on" : "cond"}
              style={{ ["--c" as string]: c.color }}
              onClick={() => adjust(on ? { conditionsRemove: [c.id] } : { conditionsAdd: [c.id] })}
            >
              {c.name}
            </button>
          );
        })}
      </div>
      {measure && (
        <div className="measure">
          到 {measure.to}：{measure.result.distance ?? "数不过去"} 格 · {measure.result.los ? "有视线" : "无视线"}
          {measure.result.adjacent && " · 相邻"}
        </div>
      )}
      <div className="actions">
        <button className={reachOn ? "on" : ""} onClick={onReach} disabled={figure.x === null}>
          移动范围
        </button>
        <button onClick={() => void run({ type: "figure.move", figureId: figure.id, x: null, y: null })} disabled={figure.x === null}>
          放回备战区
        </button>
        <button className="danger" onClick={() => void run({ type: "figure.defeat", figureId: figure.id })}>
          击败
        </button>
      </div>
      <p className="hint muted">Shift 点另一个棋子或格子测量，Alt 点格子给对方标点</p>
    </section>
  );
}

function Log({ view }: { view: TableView }) {
  const endRef = useRef<HTMLLIElement>(null);
  // 新版浏览器的 scrollIntoView 会返回 Promise，不能直接当 effect 的返回值。
  useEffect(() => {
    endRef.current?.scrollIntoView({ block: "end" });
  }, [view.log.length]);
  return (
    <ol className="log">
      {view.log.map((l) => (
        <li key={l.seq} className={[l.seat ?? "", l.undone ? "undone" : ""].join(" ")}>
          {l.text}
        </li>
      ))}
      <li ref={endRef} />
    </ol>
  );
}
