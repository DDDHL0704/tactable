import { useEffect, useMemo, useRef, useState } from "react";
import type { ConnectionState } from "../api/hub";
import { assetUrl } from "../api/rest";
import type {
  ContentPackage,
  Figure,
  Group,
  Measure,
  MeasureTarget,
  Op,
  ReachCell,
  Result,
  Seat,
  TableView,
  UnitDef,
} from "../api/types";
import { otherSeat } from "../api/types";
import { IconHeart, IconLayers, IconMelee, IconRanged, IconShield, IconSpeed, IconUndo } from "../ui/icons";
import { DicePanel } from "./DicePanel";
import { figureName, figureNo } from "./labels";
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

type Run = (op: Op) => Promise<void>;

export function Table({ view, pkg, actions, connection, pings }: Props) {
  const units = useMemo(() => new Map(pkg.units.map((u) => [u.id, u])), [pkg]);
  const tokenDefs = useMemo(() => new Map(pkg.tokens.map((t) => [t.id, t])), [pkg]);
  const conditions = useMemo(() => new Map(pkg.conditions.map((c) => [c.id, c])), [pkg]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [reach, setReach] = useState<ReachCell[] | null>(null);
  const [measure, setMeasure] = useState<{ to: string; result: Measure } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [overlay, setOverlay] = useState(true);
  // 发起攻击时先选攻击方，再在地图上点目标。
  const [targeting, setTargeting] = useState<string | null>(null);

  const selected = view.figures.find((f) => f.id === selectedId) ?? null;
  const activated = useMemo(() => new Set(view.groups.filter((g) => g.activated).map((g) => g.id)), [view.groups]);
  const me: Seat = view.you ?? "p1";
  const foe = otherSeat(me);
  const artMode = Boolean(view.map.images?.length || view.map.background);

  // 状态一变，旧的可达格和测量就可能不对了，清掉让玩家重新查。
  const lastSeq = useRef(view.seq);
  useEffect(() => {
    if (view.seq !== lastSeq.current) {
      lastSeq.current = view.seq;
      setReach(null);
      setMeasure(null);
    }
  }, [view.seq]);

  const run: Run = async (op) => {
    try {
      const r = await actions.do(op);
      if (!r.ok) setError(r.error ?? "操作没有成功");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  useEffect(() => {
    if (!targeting) return;
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && setTargeting(null);
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [targeting]);

  const attack = (attackerId: string, targetId: string) => {
    const a = view.figures.find((f) => f.id === attackerId);
    const t = view.figures.find((f) => f.id === targetId);
    if (!a || !t) return;
    setTargeting(null);
    void run({
      type: "attack.roll",
      attackerFigureId: a.id,
      targetFigureId: t.id,
      attackDice: units.get(a.unitDefId)?.attack.dice ?? [],
      defenseDice: units.get(t.unitDefId)?.defense ?? [],
    });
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
    try {
      setReach((await actions.queryReach(f.id, units.get(f.unitDefId)?.speed ?? 0)).cells);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  return (
    <div className="table">
      <TopBar
        view={view}
        me={me}
        connection={connection}
        actions={actions}
        run={run}
        artMode={artMode}
        overlay={overlay}
        onOverlay={() => setOverlay((v) => !v)}
      />
      <SeatPanel view={view} pkg={pkg} units={units} seat={me} selectedId={selectedId} onSelect={select} run={run} />
      <main className="board">
        <MapView
          map={view.map}
          figures={view.figures}
          tokens={view.tokens}
          units={units}
          tokenDefs={tokenDefs}
          conditions={conditions}
          groupsActivated={activated}
          selectedId={selectedId}
          reach={reach}
          losLines={measure?.result.losLines ?? null}
          pings={pings}
          overlay={overlay}
          onSelectFigure={(id, e) => {
            if (targeting) {
              if (id && id !== targeting) attack(targeting, id);
              else setTargeting(null);
            } else if (id && e.shiftKey && selected && id !== selected.id) {
              const f = view.figures.find((x) => x.id === id);
              void measureTo({ figureId: id }, figureName(f, units));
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
        {targeting && (
          <div className="targeting" onClick={() => setTargeting(null)}>
            点目标棋子 · Esc 取消
          </div>
        )}
        {/* 棋子详情和掷骰面板共用底部一条：宽时左右并排，窄时掷骰面板换到详情上面，不互相遮挡。 */}
        <div className="board-dock">
          {selected && (
            <Inspector
              figure={selected}
              view={view}
              pkg={pkg}
              unit={units.get(selected.unitDefId)}
              reachOn={reach !== null}
              measure={measure}
              onReach={() => void showReach(selected)}
              onClose={() => select(null)}
              onAttack={view.you ? () => setTargeting(selected.id) : undefined}
              targeting={targeting === selected.id}
              run={run}
            />
          )}
          <DicePanel view={view} pkg={pkg} units={units} run={run} />
        </div>
        {error && (
          <div className="toast" role="alert" onClick={() => setError(null)}>
            {error}
          </div>
        )}
      </main>
      <aside className="right">
        <SeatPanel view={view} pkg={pkg} units={units} seat={foe} selectedId={selectedId} onSelect={select} run={run} />
        <Log view={view} />
      </aside>
    </div>
  );
}

// ---------- 顶栏 ----------

const connectionText: Record<ConnectionState, string> = {
  connecting: "连接中",
  online: "已连接",
  reconnecting: "重新连接中",
  offline: "已断开",
};

function TopBar(p: {
  view: TableView;
  me: Seat;
  connection: ConnectionState;
  actions: TableActions;
  run: Run;
  artMode: boolean;
  overlay: boolean;
  onOverlay: () => void;
}) {
  const { view } = p;
  const vp = (s: Seat) => view.trackers.find((t) => t.owner === s && t.id.startsWith("vp"));
  const freeSeats = (["p1", "p2"] as Seat[]).filter((s) => !view.seats[s].playerId);
  const target = 40;
  return (
    <header className="topbar">
      <div className="brand">
        <span className={`conn ${p.connection}`} title={connectionText[p.connection]} />
        <strong>{view.name}</strong>
      </div>
      <div className="round-box">
        <span className="round-no">{view.round}</span>
        <span className="round-label">回合</span>
        <span className={`initiative ${view.initiative}`} title="先手">
          {view.seats[view.initiative].label}
        </span>
      </div>
      {view.mode === "skirmish" && (
        <div className="scoreboard">
          {(["p1", "p2"] as Seat[]).map((s) => {
            const t = vp(s);
            const value = t?.value ?? 0;
            return (
              <div key={s} className={`vp ${s}`}>
                {t && s === p.me && (
                  <button className="step" onClick={() => void p.run({ type: "tracker.adjust", trackerId: t.id, delta: -1 })}>
                    −
                  </button>
                )}
                <span className="vp-value">{value}</span>
                {t && s === p.me && (
                  <button className="step" onClick={() => void p.run({ type: "tracker.adjust", trackerId: t.id, delta: 1 })}>
                    +
                  </button>
                )}
                <span className="vp-bar">
                  <i style={{ width: `${Math.min(100, (value / target) * 100)}%` }} />
                </span>
              </div>
            );
          })}
        </div>
      )}
      <span className="spacer" />
      {p.artMode && (
        <button className={p.overlay ? "icon on" : "icon"} title="地形标注" onClick={p.onOverlay}>
          <IconLayers size={16} />
        </button>
      )}
      {view.you === null &&
        freeSeats.map((s) => (
          <button key={s} className={`seat-btn ${s}`} onClick={() => void p.actions.takeSeat(s)}>
            坐{view.seats[s].label}
          </button>
        ))}
      {view.you !== null && (
        <>
          <button className="icon" title="撤销" onClick={() => void p.run({ type: "undo" })}>
            <IconUndo size={16} />
          </button>
          <button className="primary" onClick={() => void p.run({ type: "round.end" })}>
            结束回合
          </button>
        </>
      )}
    </header>
  );
}

// ---------- 座位面板：单位卡和手牌 ----------

function UnitArt({ unit, seat, size }: { unit: UnitDef | undefined; seat: Seat; size: "s" | "l" }) {
  return (
    <div className={`unit-art ${seat} ${size}`}>
      {unit?.image ? <img src={assetUrl(unit.image)} alt="" /> : <span>{unit?.name.slice(0, 1) ?? "?"}</span>}
    </div>
  );
}

function DiceRow({ pkg, ids }: { pkg: ContentPackage; ids: string[] }) {
  return (
    <span className="dice-row">
      {ids.map((id, i) => {
        const d = pkg.dice.find((x) => x.id === id);
        return <i key={i} className="die" style={{ background: d?.color ?? "#888" }} title={d?.name} />;
      })}
    </span>
  );
}

function UnitStats({ unit, pkg, health = true }: { unit: UnitDef; pkg: ContentPackage; health?: boolean }) {
  return (
    <div className="unit-stats">
      {health && (
        <span className="st-health" title="生命">
          <IconHeart size={12} />
          {unit.health}
        </span>
      )}
      <span className="st-speed" title="速度">
        <IconSpeed size={12} />
        {unit.speed}
      </span>
      <span className="st-attack" title={unit.attack.type === "melee" ? "近战" : "远程"}>
        {unit.attack.type === "melee" ? <IconMelee size={12} /> : <IconRanged size={12} />}
        <DiceRow pkg={pkg} ids={unit.attack.dice} />
      </span>
      <span className="st-defense" title="防御">
        <IconShield size={12} />
        <DiceRow pkg={pkg} ids={unit.defense} />
      </span>
    </div>
  );
}

function SeatPanel(p: {
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  seat: Seat;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
  run: Run;
}) {
  const { view, pkg, seat } = p;
  const info = view.seats[seat];
  const groups = view.groups.filter((g) => g.owner === seat);
  const hand = view.zones.find((z) => z.owner === seat && z.kind === "hand");
  const deck = view.zones.find((z) => z.owner === seat && z.kind === "deck");
  const mine = view.you === seat;
  const [picking, setPicking] = useState(false);
  const armyCost = groups.reduce((sum, g) => sum + (p.units.get(g.unitDefId)?.cost ?? 0), 0);
  // 本方能用的单位：没标阵营的，或者阵营和座位一致的。
  const roster = pkg.units.filter((u) => !u.side || u.side === seat);
  return (
    <aside className={`seat-panel ${seat}`}>
      <div className="seat-head">
        <span className={`seat-dot ${info.connected ? "on" : ""}`} />
        <strong>{info.label}</strong>
        <span className="muted">{info.nickname ?? "空座"}</span>
        {groups.length > 0 && (
          <span className="army-cost" title="军队费用合计">
            {armyCost}
          </span>
        )}
      </div>
      <ul className="unit-cards">
        {groups.map((g) => (
          <UnitCard key={g.id} group={g} view={view} pkg={pkg} unit={p.units.get(g.unitDefId)} mine={mine} selectedId={p.selectedId} onSelect={p.onSelect} run={p.run} />
        ))}
      </ul>
      {mine &&
        (picking ? (
          <div className="roster">
            {roster.map((u) => (
              <button
                key={u.id}
                className="roster-item"
                onClick={() => {
                  setPicking(false);
                  void p.run({ type: "group.create", unitDefId: u.id, owner: seat });
                }}
              >
                <UnitArt unit={u} seat={seat} size="s" />
                <span>{u.name}</span>
                <span className="unit-cost">{u.cost}</span>
              </button>
            ))}
            <button className="ghost" onClick={() => setPicking(false)}>
              收起
            </button>
          </div>
        ) : (
          <button className="ghost add-group" onClick={() => setPicking(true)} disabled={roster.length === 0}>
            + 部署组
          </button>
        ))}
      <div className="card-zone">
        {mine && hand && hand.cards.length > 0 ? (
          <ul className="hand">
            {hand.cards.map((c) => {
              const def = pkg.cards.find((d) => d.id === c.defId);
              return (
                <li key={c.id} className={`mini-card ${seat}`} title={def?.text ?? undefined}>
                  {def?.image && <img src={assetUrl(def.image)} alt="" />}
                  <span className="mini-cost">{def?.cost ?? "·"}</span>
                  <strong>{def?.name ?? "?"}</strong>
                  {def?.text && <small>{def.text}</small>}
                </li>
              );
            })}
          </ul>
        ) : (
          hand && (
            <div className="card-backs" title="手牌">
              {Array.from({ length: Math.min(hand.count, 7) }, (_, i) => (
                <i key={i} className={`card-back ${seat}`} />
              ))}
            </div>
          )
        )}
        <div className="zone-counts muted">
          {hand && <span>手牌 {hand.count}</span>}
          {deck && <span>牌库 {deck.count}</span>}
        </div>
      </div>
    </aside>
  );
}

function UnitCard(p: {
  group: Group;
  view: TableView;
  pkg: ContentPackage;
  unit: UnitDef | undefined;
  mine: boolean;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
  run: Run;
}) {
  const { group: g, unit } = p;
  return (
    <li className={`unit-card ${g.owner}${g.activated ? " activated" : ""}`}>
      <UnitArt unit={unit} seat={g.owner} size="s" />
      <div className="unit-body">
        <div className="unit-title">
          <strong>{unit?.name ?? g.label}</strong>
          {unit && <span className="unit-cost">{unit.cost}</span>}
        </div>
        {unit && <UnitStats unit={unit} pkg={p.pkg} />}
        <div className="chips">
          {g.figureIds.map((id) => {
            const f = p.view.figures.find((x) => x.id === id);
            if (!f) return null;
            const ratio = unit ? Math.max(0, unit.health - f.damage) / unit.health : 1;
            const cls = ["chip", f.defeated && "defeated", f.x === null && !f.defeated && "reserve", p.selectedId === id && "selected"].filter(Boolean).join(" ");
            return (
              <button
                key={id}
                className={cls}
                onClick={() => p.onSelect(id)}
                title={f.x === null && !f.defeated ? "备战区，拖到地图上部署" : undefined}
                draggable={p.mine && f.x === null && !f.defeated}
                onDragStart={(e) => {
                  e.dataTransfer.setData("text/x-figure", id);
                  e.dataTransfer.effectAllowed = "move";
                }}
              >
                {figureNo(f, unit)}
                {!f.defeated && (
                  <i className="chip-hp">
                    <b style={{ width: `${ratio * 100}%` }} />
                  </i>
                )}
              </button>
            );
          })}
        </div>
      </div>
      {p.mine && (
        <button className="remove-group" title="删除这个部署组" onClick={() => void p.run({ type: "group.remove", groupId: g.id })}>
          ×
        </button>
      )}
      <button
        className="activate"
        title={g.activated ? "已激活" : "未激活"}
        disabled={!p.mine}
        onClick={() => void p.run({ type: "group.setActivated", groupId: g.id, activated: !g.activated })}
      />
    </li>
  );
}

// ---------- 选中棋子 ----------

function Inspector(p: {
  figure: Figure;
  view: TableView;
  pkg: ContentPackage;
  unit: UnitDef | undefined;
  reachOn: boolean;
  measure: { to: string; result: Measure } | null;
  onReach: () => void;
  onClose: () => void;
  onAttack?: () => void;
  targeting: boolean;
  run: Run;
}) {
  const { figure, unit, pkg } = p;
  const adjust = (patch: Record<string, unknown>) => void p.run({ type: "figure.adjust", figureId: figure.id, ...patch });
  const hp = unit ? Math.max(0, unit.health - figure.damage) : null;
  return (
    <section className={`inspector ${figure.owner}`}>
      <UnitArt unit={unit} seat={figure.owner} size="l" />
      <div className="inspector-body">
        <header>
          <strong>
            {unit?.name ?? "?"} <span className="muted">{figureNo(figure, unit)}</span>
          </strong>
          <button className="close" onClick={p.onClose} title="关闭">
            ×
          </button>
        </header>
        {unit && (
          <div className="hp-control">
            <button onClick={() => adjust({ damage: 1 })} title="受到 1 点伤害">
              −
            </button>
            <span>
              <IconHeart size={14} />
              <b>{hp}</b>
              <small>/{unit.health}</small>
            </span>
            <button onClick={() => adjust({ damage: -1 })} title="恢复 1 点">
              +
            </button>
          </div>
        )}
        {unit && <UnitStats unit={unit} pkg={pkg} health={false} />}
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
        {p.measure && (
          <div className="measure">
            到 {p.measure.to}：<b>{p.measure.result.distance ?? "—"}</b> 格 · {p.measure.result.los ? "有视线" : "无视线"}
            {p.measure.result.adjacent && " · 相邻"}
          </div>
        )}
        <div className="actions">
          {p.onAttack && (
            <button className={p.targeting ? "primary" : ""} onClick={p.onAttack} disabled={figure.x === null || figure.defeated}>
              攻击
            </button>
          )}
          <button className={p.reachOn ? "on" : ""} onClick={p.onReach} disabled={figure.x === null}>
            移动范围
          </button>
          <button onClick={() => void p.run({ type: "figure.move", figureId: figure.id, x: null, y: null })} disabled={figure.x === null}>
            放回备战区
          </button>
          {figure.defeated ? (
            <button onClick={() => void p.run({ type: "figure.restore", figureId: figure.id })}>恢复</button>
          ) : (
            <button className="danger" onClick={() => void p.run({ type: "figure.defeat", figureId: figure.id })}>
              击败
            </button>
          )}
        </div>
        <p className="hint muted">Shift 点另一个棋子或格子测量 · Alt 点格子标点</p>
      </div>
    </section>
  );
}

// ---------- 日志 ----------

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
