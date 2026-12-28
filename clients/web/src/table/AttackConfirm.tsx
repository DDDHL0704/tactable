import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import type { AttackPreview, AttackPreviewRequest, AttackTarget, Measure, MeasureTarget } from "../api/types";
import { IconMelee, IconRanged } from "../ui/icons";
import {
  aimCells, canPickDie, cellKey, combatant, damageBars, extras, hitOdds, hitText, leftAfter, mean, nearestCell, percent, printedDice,
  type Combatant, type Lookup,
} from "./attackPlan";
import { zhName } from "./labels";
import { Extras, LifeBar, PickDie, PoolDie, Portrait, StageRow } from "./stageParts";
import { SurgeIcon } from "./UnitStats";

type Cell = { x: number; y: number };

/** 点“攻击”时定下来的几样；没有要选的就不带。 */
export type AttackOrder = { weaponCardId?: string; cell?: Cell; attackDice?: string[] };

export type AttackConfirmProps = {
  look: Lookup;
  attackerId: string;
  target: AttackTarget;
  /** 在地图上点中的那一格，大型目标用它做默认。 */
  clicked?: Cell;
  /** 能换的武器；reach 为假是打不到这个目标。只有一件或者没有武器牌时是空的。 */
  weapons: { id: string; label: string; reach: boolean }[];
  weaponId: string | null;
  onWeapon: (id: string) => void;
  queryPreview: (r: AttackPreviewRequest) => Promise<AttackPreview | null>;
  queryMeasure: (from: MeasureTarget, to: MeasureTarget) => Promise<Measure>;
  /** 上一次点“攻击”没成功的原因。 */
  error: string | null;
  onAttack: (order: AttackOrder) => Promise<boolean>;
  /** 不打了，回到选目标；没有退路（效果规定必须打）时不给。 */
  onBack?: () => void;
  backLabel?: string;
};

/** 刚弹出来这么久之内不收点击：双击棋子的第二下常常正好落在“攻击”上。 */
const SETTLE = 250;

/**
 * 攻击确认：点了目标先停在这里，看清打不打得中、大概打多少，点“攻击”才提交，在那之前不花行动。
 * 数字都来自服务器的攻击预览。预览拿不到时只摆印着的骰子、距离和双方，不自己估算。
 */
export function AttackConfirm(p: AttackConfirmProps) {
  const { look, target } = p;
  const { view, pkg } = look;
  const attacker = view.figures.find((f) => f.id === p.attackerId);
  const me = combatant({ kind: "figure", id: p.attackerId }, look);
  const foe = combatant(target, look);

  // 大型目标：每个占格量一次距离和视线，默认瞄准看得见的最近一格，玩家可以换。
  const cells = useMemo(() => aimCells(target, view), [target, view]);
  const order = view.viewOrder ?? view.seq;
  // 预览拿不到时自己量一次距离。
  const [lost, setLost] = useState(false);
  const spots = useMemo(() => (cells.length ? cells : lost ? standingOn(target, view) : []), [cells, lost, target, view]);
  const measured = useCells(spots, p.attackerId, p.queryMeasure, order);
  const [chosen, setChosen] = useState<Cell | null>(null);
  const cell = cells.length ? (chosen ?? nearestCell(cells, measured, p.clicked)) : undefined;

  // 自己挑骰子的单位：挑满了才问期望。规则在内容包里；效果另给的（包里没有）按预览说的来。
  const printed = attacker ? printedDice(attacker, target, p.weaponId, look) : null;
  const [picked, setPicked] = useState<string[]>([]);
  useEffect(() => setPicked([]), [p.weaponId]);
  const base: AttackPreviewRequest = {
    attackerFigureId: p.attackerId,
    target: { kind: target.kind, id: target.id },
    ...(p.weaponId ? { weaponCardId: p.weaponId } : {}),
    ...(cell ? { cell } : {}),
  };
  const [asked, setAsked] = useState<AttackPreview["needsDiceChoice"]>(null);
  const rule = printed?.diceChoice ?? (asked ? { count: asked.count, limits: Object.fromEntries(asked.options.map((id) => [id, asked.count])) } : null);
  const ready = !rule || picked.length === rule.count;
  const { preview, stale } = usePreview(p.queryPreview, rule && ready ? { ...base, attackDice: picked } : base, order);
  // 第一份预览还在路上：四行先占好位置，数字来了面板不跳。
  const waiting = stale && !preview;
  useEffect(() => {
    if (preview?.needsDiceChoice) setAsked(preview.needsDiceChoice);
    setLost(!preview && !stale);
  }, [preview, stale]);

  const spot = cell ?? spots[0];
  const distance = preview ? preview.distance : ((spot && measured.get(cellKey(spot))?.distance) ?? null);
  const melee = (preview?.weapon.type ?? printed?.type) === "melee";
  const attackDice = rule ? [] : (preview?.attackDice.map((d) => d.dieId) ?? printed?.attack ?? []);
  const defenseDice = preview?.defenseDice.map((d) => d.dieId) ?? printed?.defense ?? [];
  const odds = ready ? preview?.odds : null;
  const refused = preview && !stale && !preview.canSubmit && ready ? (preview.reason ?? "现在不能这样攻击") : null;
  const blocked = Boolean(refused) || !ready;

  const opened = useRef(performance.now());
  const [sending, setSending] = useState(false);
  const attack = async () => {
    if (sending || blocked || performance.now() - opened.current < SETTLE) return;
    setSending(true);
    const ok = await p.onAttack({ ...(p.weaponId ? { weaponCardId: p.weaponId } : {}), ...(cell ? { cell } : {}), ...(rule ? { attackDice: picked } : {}) });
    // 成功时面板跟着桌面的变化收起，失败就留在原处，写出原因。
    if (!ok) setSending(false);
  };
  const back = () => {
    if (!sending && performance.now() - opened.current >= SETTLE) p.onBack?.();
  };

  const panel = useRef<HTMLElement>(null);
  const go = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    const before = document.activeElement;
    if (!covered(panel.current)) go.current?.focus({ preventScroll: true });
    return () => {
      if (before instanceof HTMLElement && before.isConnected) before.focus({ preventScroll: true });
    };
  }, []);
  // 键盘：回车攻击，Esc 回到选目标。在捕获阶段截住，桌面自己的 Esc 会把选目标也一起取消。
  const keys = useRef({ attack, back });
  keys.current = { attack, back };
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // 剧情、设置这些窗口盖在上面时按键归它们，别让回车点到底下的“攻击”。
      if (covered(panel.current)) {
        if ((e.key === "Enter" || e.key === " ") && panel.current?.contains(document.activeElement)) e.preventDefault();
        return;
      }
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopImmediatePropagation();
        return keys.current.back();
      }
      if (e.key === "Tab") return keepInside(panel.current, e);
      if (e.key !== "Enter") return;
      // 用键盘点目标时手指还按着回车，连发的不算。
      if (e.repeat) return e.preventDefault();
      // 停在别的按钮上（换武器、挑骰子、换个目标）时，回车就是点那个按钮。
      const on = document.activeElement;
      if (on instanceof HTMLButtonElement && on !== go.current && panel.current?.contains(on)) return;
      e.preventDefault();
      void keys.current.attack();
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, []);

  if (!attacker || !me || !foe) return null;
  const only = p.weapons.length > 1 ? null : (preview?.weapon.name ?? p.weapons[0]?.label ?? null);
  const health = preview?.targetHealth ?? foe;
  const bars = odds ? damageBars(odds.damage, health.left) : [];
  const tallest = Math.max(...bars.map((b) => b.p), 0.01);

  return (
    <div className="modal-backdrop duel-backdrop" onClick={(e) => e.target === e.currentTarget && back()}>
      <section className="duel" role="dialog" aria-modal="true" aria-label={`${me.name}攻击${foe.name}`} ref={panel}>
        <div className="duel-body">
          <div className="duel-sides">
            <Side who={me}>
              {p.weapons.length > 1 ? (
                <span className="duel-weapons" role="group" aria-label="武器">
                  {p.weapons.map((w) => (
                    <button key={w.id} type="button" className={w.id === p.weaponId ? "on" : undefined} aria-pressed={w.id === p.weaponId} disabled={!w.reach} title={w.reach ? undefined : "打不到这个目标"} onClick={() => p.onWeapon(w.id)}>
                      {w.label}
                    </button>
                  ))}
                </span>
              ) : (
                <span className="duel-with">{only ?? (melee ? "近战攻击" : "远程攻击")}</span>
              )}
            </Side>
            <span className="duel-mid">
              {melee ? <IconMelee size={22} /> : <IconRanged size={22} />}
              <b>{melee ? "近战" : distance === null ? "远程" : `${distance} 格`}</b>
            </span>
            <Side who={foe} foe />
            <Pool
              ids={attackDice}
              dice={pkg.dice}
              extra={preview ? extras("attack", preview) : []}
              slots={rule ? { count: rule.count, picked, onDrop: (i) => setPicked(picked.filter((_, n) => n !== i)) } : undefined}
            />
            <Pool foe ids={defenseDice} dice={pkg.dice} extra={preview ? extras("defense", preview) : []} />
          </div>

          <div className={stale ? "duel-rows stale" : "duel-rows"}>
            {rule && !ready && (
              <StageRow name="选骰" value={`${picked.length} / ${rule.count}`}>
                <span className="duel-picks">
                  {Object.keys(rule.limits).map((id) => {
                    const def = pkg.dice.find((d) => d.id === id);
                    return <PickDie key={id} def={def} label={`加一颗${def ? zhName(def) : "骰子"}`} disabled={!canPickDie(id, picked, rule, pkg)} onClick={() => setPicked([...picked, id])} />;
                  })}
                </span>
              </StageRow>
            )}
            {cells.length > 0 && (
              <StageRow name="瞄准">
                <AimGrid cells={cells} measured={measured} at={cell} onPick={setChosen} />
              </StageRow>
            )}
            {ready && (waiting || preview || distance !== null) && (
              <StageRow name="命中" value={odds && hitOdds(odds.hit)} tone={odds ? (odds.hit >= 1 - 1e-9 ? "good" : odds.hit <= 1e-9 ? "bad" : undefined) : undefined}>
                {preview ? hitText({ ...preview, odds: odds ?? null }) : distance !== null && `相距 ${distance} 格`}
                {odds && odds.fullDodge > 1e-9 && <p>对方有 {percent(odds.fullDodge)} 的机会完全避开</p>}
              </StageRow>
            )}
            {ready && waiting && <StageRow name="涌动" />}
            {ready && preview && (
              <StageRow name="涌动" value={odds && <About n={mean(odds.surgeMean)} unit="点" />}>
                {preview.surges.length > 0 ? (
                  <ul className="duel-surges">
                    {preview.surges.map((s, i) => (
                      <li key={i}>
                        <i className="s-surge" title={`花 ${s.cost} 点涌动`}>
                          {Array.from({ length: s.cost }, (_, n) => (
                            <SurgeIcon key={n} />
                          ))}
                        </i>
                        {s.label}
                      </li>
                    ))}
                  </ul>
                ) : (
                  "没有能换的效果"
                )}
              </StageRow>
            )}
            {ready && waiting && (
              <StageRow name="伤害">
                <span className="duel-bars" />
              </StageRow>
            )}
            {odds && (
              <StageRow name="伤害" value={<About n={mean(odds.damageMean)} unit="点" />}>
                掷出约 {mean(odds.damageRolledMean)}，对方挡掉约 {mean(odds.blockMean)}
                <ol className="duel-bars" aria-label="每个伤害值的概率">
                  {bars.map((b) => (
                    <li key={b.from} className={b.kills ? "kills" : b.from === 0 ? "none" : undefined}>
                      <span>{b.p > 0 ? percent(b.p).replace("不到 ", "<") : ""}</span>
                      <i style={{ height: b.p > 0 ? Math.max(2, Math.round((b.p / tallest) * 36)) : 0 }} />
                      <b>{b.more ? `≥${b.from}` : b.from}</b>
                    </li>
                  ))}
                </ol>
              </StageRow>
            )}
            <StageRow name="目标" value={odds && odds.defeat !== null && <><small>{foe.end}</small>{percent(odds.defeat)}</>}>
              生命 {health.left} / {health.max}
              {odds && health.left > 0 && `，打完平均剩 ${mean(leftAfter(odds.damage, health.left))}`}
              <LifeBar left={health.left} max={health.max} after={odds ? leftAfter(odds.damage, health.left) : undefined} />
            </StageRow>
          </div>
          {ready && preview && preview.notes.length > 0 && <p className="duel-notes">没算进去：{preview.notes.join("；")}</p>}
        </div>

        <footer className="duel-foot">
          <p role="status">{p.error ?? refused}</p>
          {p.onBack && (
            <button type="button" onClick={back} disabled={sending}>
              {p.backLabel ?? "换个目标"}
            </button>
          )}
          <button type="button" className="primary duel-go" ref={go} onClick={() => void attack()} disabled={blocked || sending}>
            攻击
          </button>
        </footer>
      </section>
    </div>
  );
}

/** 平均数前面写“约”，字比数字小。 */
const About = ({ n, unit }: { n: string; unit: string }) => (
  <>
    <small>约</small>
    {n}
    <small className="unit">{unit}</small>
  </>
);

/** 一方：头像、名字、身上的状态，进攻方下面是武器。 */
function Side({ who, foe, children }: { who: Combatant; foe?: boolean; children?: ReactNode }) {
  return (
    <div className={`duel-side ${foe ? "foe" : ""} ${who.seat ?? "neutral"}`}>
      <Portrait who={who} />
      <div className="duel-who">
        <strong>{who.name}</strong>
        {children}
        {who.conditions.length > 0 && (
          <span className="duel-conds">
            {who.conditions.map((c) => (
              <span key={c.id} style={{ ["--c" as string]: c.color }} title={c.textZh ?? undefined}>
                {zhName(c)}
              </span>
            ))}
          </span>
        )}
      </div>
    </div>
  );
}

/** 一方要掷的骰子，下面写多出来的骰子和加成是谁给的。slots 是自己挑骰子时的空位，点已挑的就放回去。 */
function Pool({ ids, dice, extra, foe, slots }: {
  ids: string[];
  dice: Lookup["pkg"]["dice"];
  extra: ReturnType<typeof extras>;
  foe?: boolean;
  slots?: { count: number; picked: string[]; onDrop: (i: number) => void };
}) {
  const def = (id: string | undefined) => dice.find((d) => d.id === id);
  return (
    <div className={foe ? "duel-pool foe" : "duel-pool"}>
      <span className="duel-dice">
        {slots
          ? Array.from({ length: slots.count }, (_, i) => {
              const d = def(slots.picked[i]);
              return <PickDie key={i} def={d} label={d ? `放回${zhName(d)}` : "还没选"} disabled={!d} onClick={() => slots.onDrop(i)} />;
            })
          : ids.map((id, i) => <PoolDie key={i} def={def(id)} />)}
        {!slots && ids.length === 0 && <em>{foe ? "没有防御骰" : "没有骰子"}</em>}
      </span>
      <Extras items={extra} dice={dice} />
    </div>
  );
}

/** 目标站的那一格，只在拿不到预览、要自己量距离时用；门在格子边上，量不了。 */
function standingOn(target: AttackTarget, view: Lookup["view"]): Cell[] {
  const at = target.kind === "figure" ? view.figures.find((f) => f.id === target.id) : target.kind === "token" ? view.tokens.find((t) => t.id === target.id) : undefined;
  return at && at.x !== null && at.y !== null ? [{ x: at.x, y: at.y }] : [];
}

/**
 * 大型目标的占格小图，格里写距离。哪一格都能点：测距把目标自己的身体也算成遮挡，和攻击的视线判定不一样，
 * 不能拿来说“看不见”。打不了的格由攻击预览说明原因。
 */
function AimGrid({ cells, measured, at, onPick }: { cells: Cell[]; measured: Measured; at?: Cell; onPick: (c: Cell) => void }) {
  const left = Math.min(...cells.map((c) => c.x));
  const top = Math.min(...cells.map((c) => c.y));
  return (
    <span className="duel-aim" role="group" aria-label="瞄准哪一格">
      {cells.map((c) => {
        const on = c.x === at?.x && c.y === at?.y;
        return (
          <button
            key={cellKey(c)}
            type="button"
            style={{ gridColumn: c.x - left + 1, gridRow: c.y - top + 1 }}
            className={on ? "on" : undefined}
            aria-pressed={on}
            aria-label={`第 ${c.y + 1} 行第 ${c.x + 1} 列`}
            onClick={() => onPick(c)}
          >
            {measured.get(cellKey(c))?.distance ?? ""}
          </button>
        );
      })}
    </span>
  );
}

type Measured = Map<string, { distance: number | null; los: boolean }>;

/** 大型目标各占格的距离和视线。桌面变了重新量；量不出来的当作还不知道，不挡着选。 */
function useCells(cells: Cell[], from: string, query: AttackConfirmProps["queryMeasure"], order: number): Measured {
  const [got, setGot] = useState<Measured>(() => new Map());
  const key = cells.map(cellKey).join(" ");
  useEffect(() => {
    if (!cells.length) return;
    let live = true;
    void Promise.all(cells.map((c) => query({ figureId: from }, c).then((m) => [cellKey(c), { distance: m.distance, los: m.los }] as const, () => null))).then((all) => {
      if (live) setGot(new Map(all.filter((x) => x !== null)));
    });
    return () => {
      live = false;
    };
    // cells 按内容比（key），order 是桌面的版本。
  }, [key, from, order]);
  return got;
}

/**
 * 问服务器这一下打得怎么样。桌面变了、换了武器或瞄准的格就重问，等的时候旧数字压暗留着，免得整块闪。
 * 问不到（旧服务器没有这个接口、断线）时 preview 是 null，面板照样能攻击。
 */
function usePreview(query: AttackConfirmProps["queryPreview"], request: AttackPreviewRequest, order: number) {
  const key = `${order} ${JSON.stringify(request)}`;
  const [got, setGot] = useState<{ key: string; preview: AttackPreview | null } | null>(null);
  useEffect(() => {
    let live = true;
    query(request).then(
      (preview) => live && setGot({ key, preview }),
      (e) => {
        console.info(`[tactable] 攻击预览没有拿到，面板只列骰子和距离：${e instanceof Error ? e.message : String(e)}`);
        if (live) setGot({ key, preview: null });
      },
    );
    return () => {
      live = false;
    };
    // key 就是这次提问的全部内容。
  }, [key]);
  return { preview: got?.preview ?? null, stale: got?.key !== key };
}

/** 面板正中间是不是被别的窗口盖住了。 */
function covered(box: HTMLElement | null) {
  if (!box) return false;
  const r = box.getBoundingClientRect();
  const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
  return top !== null && !box.contains(top);
}

/** Tab 在面板里转圈，不跑到后面的桌面上。 */
function keepInside(box: HTMLElement | null, e: KeyboardEvent) {
  const stops = [...(box?.querySelectorAll<HTMLElement>("button:not(:disabled)") ?? [])];
  const at = stops.indexOf(document.activeElement as HTMLElement);
  if (!stops.length) return;
  const next = e.shiftKey ? (at <= 0 ? stops.length - 1 : at - 1) : at === stops.length - 1 ? 0 : at + 1;
  e.preventDefault();
  stops[next].focus();
}
