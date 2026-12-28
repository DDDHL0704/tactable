import { useEffect, useReducer, useRef, useState, type ReactNode } from "react";
import type { ChoiceView, Roll, Seat, TableView } from "../api/types";
import { IconMelee, IconRanged } from "../ui/icons";
import { playCue } from "../ui/sound";
import { Side } from "./AttackConfirm";
import { combatant, unquoted, type Combatant, type Lookup } from "./attackPlan";
import { conclusion, currentBattle, damageTerms, dieOptions, fallOf, hitLine, isBattle, isCounted, LAST_STEP, lifeChange, surgeLine, trackSeen, type ChoiceOption } from "./battle";
import { optionLabel, optionParts } from "./choiceText";
import { Die, faceText, useRollAnimation, weaponName, type RollAnim } from "./DicePanel";
import { figureName, zhName } from "./labels";
import { reducedMotion, STAGE_STEP } from "./moments";
import { Extras, LifeBar, StageRow, useDuelKeys } from "./stageParts";
import { SurgeIcon } from "./UnitStats";
import { weaponLabel } from "./weapons";

const FAST_KEY = "battle-fast";

export type Battle = {
  /** 摆着的那一次攻击；没有就是 null。 */
  roll: Roll | null;
  /** 收成一条、让出地图的那一次。 */
  folded: Roll | null;
  /** 从历史里翻开的旧记录。 */
  review: boolean;
  anim: RollAnim | null;
  /** 掷骰前的桌面：目标原来的生命、打掉以前的样子都从这里拿。旧记录没有。 */
  before: TableView | null;
  close: () => void;
  fold: () => void;
  unfold: () => void;
  open: (id: string) => void;
};

/**
 * 现在该摆哪一次攻击。没结算完的一直摆着，结算完的摆到玩家点“继续”；进房、刷新时已经打完的不再翻出来。
 * 撤销以后这次攻击没了就跟着收起，退回没结算完的那一步就照那一步摆。
 */
export function useBattle(view: TableView): Battle {
  const anim = useRollAnimation(view.rolls, view.seq);
  // 在渲染里跟着桌面更新：新的攻击第一次画出来时就知道该摆哪一次，不会先闪一下别的。
  const ref = useRef<{ view: TableView; seen: ReadonlySet<string>; before: Map<string, TableView> } | null>(null);
  ref.current ??= {
    view,
    seen: new Set(view.rolls.filter((r) => isBattle(r) && r.applied).map((r) => r.id)),
    before: new Map(view.rolls.filter((r) => isBattle(r) && !r.applied).map((r) => [r.id, view])),
  };
  if (ref.current.view !== view) {
    const { view: prev, seen, before } = ref.current;
    const now = trackSeen(seen, prev, view);
    const known = new Set(prev.rolls.map((r) => r.id));
    const live = view.rolls.filter((r) => isBattle(r) && !now.has(r.id));
    ref.current = { view, seen: now, before: new Map(live.map((r) => [r.id, before.get(r.id) ?? (known.has(r.id) ? view : prev)])) };
  }
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  // 收起、翻开都记着是哪一次、打完没有：打完了或者又来一次，自己回到该看的那一份。
  const [away, setAway] = useState<string | null>(null);
  const [opened, setOpened] = useState<{ id: string; over: string | null } | null>(null);
  const now = currentBattle(view, ref.current.seen);
  const key = (r: Roll | null) => r && `${r.id} ${r.applied}`;
  const old = opened && opened.over === key(now) ? (view.rolls.find((r) => r.id === opened.id) ?? null) : null;
  const folded = !old && now && away === key(now) ? now : null;
  const roll = old ?? (folded ? null : now);
  return {
    roll,
    folded,
    review: Boolean(old),
    anim: roll && anim?.rollId === roll.id ? anim : null,
    before: (roll && !old && ref.current.before.get(roll.id)) || null,
    close: () => {
      if (old) return setOpened(null);
      if (!now) return;
      ref.current = { ...ref.current!, seen: new Set([...ref.current!.seen, now.id]) };
      redraw();
    },
    fold: () => setAway(key(now)),
    unfold: () => setAway(null),
    open: (id) => (id === now?.id ? setAway(null) : setOpened({ id, over: key(now) })),
  };
}

/** 收起来看地图时留的一条，点了回到战斗。 */
export function BattleStrip({ battle, look }: { battle: Battle; look: Lookup }) {
  const r = battle.folded;
  if (!r) return null;
  return (
    <button type="button" className="duel-strip" onClick={battle.unfold}>
      <span>
        {who(r, look).name} 攻击 {foeOf(r, look).name}
      </span>
      <b>回到战斗</b>
    </button>
  );
}

const nobody = (name: string, seat: Combatant["seat"]): Combatant => ({ name, seat, image: null, color: null, left: 0, max: 0, conditions: [], end: "击败" });

/** 进攻方；看不见的（暗面）只写座位颜色。 */
const who = (r: Roll, look: Lookup) => (r.attackerFigureId ? combatant({ kind: "figure", id: r.attackerFigureId }, look, true) : null) ?? nobody("对方", r.seat);

/** 挨打的一方。被打掉的物件已经不在桌上，从开打前的桌面里找；再没有就用骰卡里记的名字。 */
const foeOf = (r: Roll, look: Lookup, before?: TableView | null) => {
  const target = r.target ?? (r.targetFigureId ? { kind: "figure" as const, id: r.targetFigureId } : null);
  const find = (view: TableView) => target && combatant(target, { ...look, view }, true);
  return find(look.view) ?? (before ? find(before) : null) ?? nobody(r.targetLabel ?? "目标", null);
};

export type BattleStageProps = {
  look: Lookup;
  battle: Battle;
  /** 这次攻击里停下来等人选的；轮到自己时带选项。 */
  choice: ChoiceView | null;
  /** 不在骰子和涌动那一行上选的待选，用平常的待选区画。 */
  panel: ReactNode;
  sending: boolean;
  onResolve: (optionId: string) => void;
  name: (seat: Seat) => string;
  /** 刚从确认面板接过来：原地变，不再弹一次。 */
  still: boolean;
};

/** 战斗过程：骰子落定后，命中、涌动、伤害、目标一行行出来，停在结论上，点“继续”才收起。双方看到的是同一份。 */
export function BattleStage(p: BattleStageProps) {
  const r = p.battle.roll;
  return r && <Stage {...p} key={r.id} roll={r} />;
}

function Stage({ look, battle, choice, panel, sending, onResolve, name, still, roll: r }: BattleStageProps & { roll: Roll }) {
  const { view, pkg } = look;
  const { anim, review } = battle;
  const [fast, setFast] = useState(() => localStorage.getItem(FAST_KEY) === "1");
  // 第一次画出来时是不是紧接着确认面板，之后不再变，免得又弹一次。
  const [joined] = useState(still);
  const { step, skip } = useSteps(anim, fast || review);
  // 跳过以后骰子也直接停住。
  const rolling = step === 0 ? anim : null;

  const me = who(r, look);
  const foe = foeOf(r, look, battle.before);
  const fell = fallOf(r, view);
  const hit = hitLine(r);
  const surge = surgeLine(r);
  const damage = damageTerms(r);
  const was = battle.before && foeOf(r, { ...look, view: battle.before });
  const life = lifeChange(r, was);
  const fate = r.applied ? (fell ?? (r.steps?.target?.defeated ? (was ?? foe).end : null)) : null;
  const end = conclusion(r, foe.name, fate);
  const done = step >= LAST_STEP;
  // 等人重掷时合计还没算出来，涌动和伤害两行先空着。
  const counted = isCounted(r);
  const settled = r.applied && done;

  // 轮到我：重掷直接点骰子，涌动在涌动那一行，别的用平常的待选区。没结算完才归这个面板管。
  const mine = choice?.id ? choice : null;
  const reroll = dieOptions(mine, r);
  const surging = mine?.kind === "surge";
  const others = mine && reroll.size ? (mine.options ?? []).filter((o) => !reroll.has(Number(o.id)) || !/第 \d+ 颗/.test(o.label)) : [];
  // 是哪张牌、哪条能力让选的；就是打架的这两位自己时不用再写一遍名字。
  const source = choice?.source && ![me.name, foe.name].includes(choice.source.label) ? choice.source.label : null;
  const waiting = choice && !mine ? (view.action?.waitingFor ?? null) : null;

  const opened = useRef(performance.now());
  const next = () => {
    // 确认面板的“攻击”就在同一个位置，双击的第二下不算。
    if (performance.now() - opened.current < 250) return;
    if (!done) skip();
    else if (r.applied) battle.close();
  };
  const box = useRef<HTMLElement>(null);
  const go = useRef<HTMLButtonElement>(null);
  useEffect(() => box.current?.focus({ preventScroll: true }), []);
  useEffect(() => {
    if (!settled) return;
    go.current?.focus({ preventScroll: true });
    if (review) return;
    // 刚打开的那一刻动画还没挂上，会先当成演完了；等一下再响，挂上了就不响。
    const t = window.setTimeout(() => {
      if (document.hidden) return;
      if (fate) playCue("defeat");
      else if (life ? life.after < life.before : damage.net > 0) playCue("hit");
    }, 30);
    return () => window.clearTimeout(t);
  }, [settled]);
  useDuelKeys(box, go, { enter: next, escape: () => (settled || review ? battle.close() : battle.fold()) });

  const weapon = weaponName(r, view, pkg);
  const armed = weapon && weaponLabel(weapon, view.zones, pkg.cards, r.weaponCardId!);
  const melee = r.measure?.ranged === false;
  const distance = r.measure?.distance ?? null;
  const pool = (side: "attack" | "defense") => (
    <div className={side === "defense" ? "duel-pool foe" : "duel-pool"}>
      <span className="duel-dice">
        {r.dice.map((d, i) => {
          if (d.pool !== side) return null;
          const def = pkg.dice.find((x) => x.id === d.dieId);
          const die = <Die key={i} die={d} def={def} landAt={rolling?.land.get(i)} token={rolling?.token} />;
          const option = step > 0 ? reroll.get(i) : undefined;
          return option ? (
            <button key={i} type="button" className="duel-reroll" disabled={sending} onClick={() => onResolve(option.id)} aria-label={`重掷${def ? zhName(def) : "骰子"}，现在是${faceText(def?.faces[d.face])}`}>
              {die}
            </button>
          ) : (
            die
          );
        })}
        {!r.dice.some((d) => d.pool === side) && <em>{side === "defense" ? "没有防御骰" : "没有骰子"}</em>}
      </span>
      {step > 0 && <Extras items={diceNotes(r, side, look)} dice={pkg.dice} />}
    </div>
  );

  return (
    <div className="modal-backdrop duel-backdrop">
      <section className={joined ? "duel still" : "duel"} role="dialog" aria-modal="true" aria-label={`${me.name}攻击${foe.name}`} tabIndex={-1} ref={box} onClick={() => !done && next()}>
        <div className="duel-body">
          <div className="duel-sides">
            <Side who={me}>
              <span className="duel-with">{armed ?? (melee ? "近战攻击" : "远程攻击")}</span>
            </Side>
            <span className="duel-mid">
              {melee ? <IconMelee size={22} /> : <IconRanged size={22} />}
              <b>{melee ? "近战" : distance === null ? "远程" : `${distance} 格`}</b>
            </span>
            <Side who={life ? { ...foe, left: done ? life.after : life.before, max: life.max } : foe} foe />
            {pool("attack")}
            {pool("defense")}
          </div>

          <div className="duel-rows battle">
            {step > 0 && reroll.size > 0 && (
              <StageRow name="重掷">
                <p>
                  {source && !mine!.prompt?.includes(source) && `${source}：`}
                  {mine!.prompt}
                </p>
                <span className="duel-options">
                  {others.map((o) => (
                    <button key={o.id} type="button" disabled={sending} onClick={() => onResolve(o.id)}>
                      {o.label === "结束重掷" ? "不重掷了" : o.label}
                    </button>
                  ))}
                </span>
              </StageRow>
            )}
            <StageRow name="命中" shown={step >= 1} value={step >= 1 && hit.hit !== null && (hit.hit ? "命中" : "未命中")} tone={hit.hit === false ? "bad" : "good"}>
              {step >= 1 && hit.text}
              {step >= 1 && hit.why && <p className="duel-why">{hit.why}</p>}
            </StageRow>
            <StageRow name="涌动" shown={step >= 2 && counted} value={step >= 2 && counted && <Left n={surge.left} />}>
              {step >= 2 && counted && surge.text}
              {step >= 2 && surge.spent.length > 0 && (
                <ul className="duel-surges">
                  {surge.spent.map((s, i) => (
                    <li key={i}>
                      <Cost n={s.cost} />
                      {unquoted(s.label)}
                    </li>
                  ))}
                </ul>
              )}
              {step >= 2 && surging && <SurgeButtons choice={mine!} sending={sending} onResolve={onResolve} />}
            </StageRow>
            <StageRow name="伤害" shown={step >= 3 && counted} value={step >= 3 && counted && <>{damage.net}<small className="unit">点</small></>}>
              {step >= 3 && counted &&
                (damage.terms.length ? (
                  <span className="duel-sum">
                    {damage.terms.map((t, i) => (
                      <span key={i}>
                        {t.sign && <i>{t.sign}</i>}
                        <b>{t.n}</b>
                        {t.text}
                      </span>
                    ))}
                  </span>
                ) : (
                  "没打中，不算伤害"
                ))}
            </StageRow>
            <StageRow name="目标" shown={settled} value={settled && fate} tone="bad">
              {life && (
                <>
                  生命 {life.before}
                  {settled && life.after !== life.before && ` → ${life.after}`} / {life.max}
                  <LifeBar left={life.before} max={life.max} after={settled ? life.after : undefined} />
                </>
              )}
              {!life && settled && (r.damageSuffered != null ? `实际扣掉 ${r.damageSuffered} 点生命` : foe.name)}
              {settled && <Aftermath roll={r} look={look} />}
            </StageRow>
          </div>
          {done && mine && !reroll.size && !surging && <div className="duel-ask">{panel}</div>}
          {done && r.attackDetails && r.attackDetails.length > 0 && (
            <details className="roll-details">
              <summary>逐步明细</summary>
              <ol>
                {r.attackDetails.map((d, i) => (
                  <li key={i}>{d}</li>
                ))}
              </ol>
            </details>
          )}
        </div>

        <footer className="duel-foot">
          <p role="status" className={settled ? (hit.hit === false ? "duel-end miss" : "duel-end") : "duel-wait"}>
            {settled ? end : done && waiting ? `等${name(waiting)}选择${source ? `：${source}` : ""}` : null}
          </p>
          <label className="duel-fast" title="骰子和结果一次出完">
            <input
              type="checkbox"
              checked={fast}
              onChange={(e) => {
                localStorage.setItem(FAST_KEY, e.target.checked ? "1" : "0");
                setFast(e.target.checked);
              }}
            />
            快速结算
          </label>
          {!r.applied && done && (
            <button type="button" onClick={battle.fold}>
              看地图
            </button>
          )}
          {(!done || r.applied) && (
            <button type="button" className="primary duel-go" ref={go} onClick={(e) => (e.stopPropagation(), next())}>
              {done ? (review ? "关闭" : "继续") : "跳过"}
            </button>
          )}
        </footer>
      </section>
    </div>
  );
}

const Left = ({ n }: { n: number }) => (
  <>
    <small>剩</small>
    {n}
    <small className="unit">点</small>
  </>
);

const Cost = ({ n }: { n: number }) => (
  <i className="s-surge" title={`花 ${n} 点涌动`}>
    {Array.from({ length: n }, (_, i) => (
      <SurgeIcon key={i} />
    ))}
  </i>
);

/** 花涌动的按钮：花几点、换什么，下面写选了以后会怎样。 */
function SurgeButtons({ choice, sending, onResolve }: { choice: ChoiceView; sending: boolean; onResolve: (id: string) => void }) {
  return (
    <span className="duel-options surge">
      {(choice.options ?? []).map((o: ChoiceOption) => {
        const cost = Number(/^花 (\d+) 点：/.exec(o.label)?.[1] ?? 0);
        return (
          <button key={o.id} type="button" className={cost ? undefined : "pass"} disabled={sending} onClick={() => onResolve(o.id)}>
            <span>
              {cost > 0 && <Cost n={cost} />}
              {cost > 0 ? unquoted(optionParts(o.label, false)[1]) : optionLabel(o.label, choice.prompt)}
            </span>
            {o.preview && <small>{o.preview}</small>}
          </button>
        );
      })}
    </span>
  );
}

/** 骰子下面的小字：多出来的骰子是谁给的，哪颗重掷过、原来是什么。 */
function diceNotes(r: Roll, side: "attack" | "defense", look: Lookup) {
  const s = r.steps;
  if (!s) return [];
  const here = (i: number) => r.dice[i]?.pool === side;
  const def = (i: number) => look.pkg.dice.find((d) => d.id === r.dice[i].dieId);
  return [
    ...s.attackSources.filter((x) => here(x.dieIndex)).map((x) => ({ key: `s${x.dieIndex}`, dieId: r.dice[x.dieIndex].dieId, count: 1, text: x.source })),
    ...s.rerolls.filter((x) => here(x.dieIndex)).map((x, i) => ({
      key: `r${i}`, dieId: r.dice[x.dieIndex].dieId, count: 1,
      text: `${x.source ? `${x.source}：` : ""}重掷，${faceText(def(x.dieIndex)?.faces[x.fromFace])} 换成 ${faceText(def(x.dieIndex)?.faces[x.toFace])}`,
    })),
  ];
}

const REASON = { blast: "爆炸波及", cleave: "顺劈", effect: "效果" };

/** 打完带来的别的变化：波及到谁、谁多了什么状态。 */
function Aftermath({ roll: r, look }: { roll: Roll; look: Lookup }) {
  const s = r.steps;
  if (!s || (!s.others.length && !s.conditions.length)) return null;
  return (
    <ul className="duel-after">
      {s.others.map((o, i) => (
        <li key={`o${i}`}>
          {REASON[o.reason]}：{o.label} 受到 {o.damage} 点伤害
        </li>
      ))}
      {s.conditions.map((c, i) => {
        const def = look.pkg.conditions.find((x) => x.id === c.conditionId);
        return (
          <li key={`c${i}`}>
            {figureName(look.view.figures.find((f) => f.id === c.figureId), look.units)} {c.change === "gained" ? "获得" : "去掉"}
            <b style={{ color: def?.color }}>{def ? zhName(def) : c.conditionId}</b>
          </li>
        );
      })}
    </ul>
  );
}

/**
 * 演到第几步。骰子滚完才开始出结果，之后每隔一会儿出一行；重掷时从骰子重新来。
 * 没有动画（刷新、重连、翻旧记录、减少动态效果、快速结算）就直接在最后一步。
 */
function useSteps(anim: RollAnim | null, instant: boolean) {
  const [skipped, setSkipped] = useState<number | null>(null);
  const token = anim && anim.token !== skipped && !instant && !reducedMotion() ? anim.token : null;
  // 骰子播完 anim 就清掉了，后面几行还要接着出，所以记住是哪一次。
  const [run, setRun] = useState<number | null>(token);
  if (token !== null && token !== run) setRun(token);
  const [played, setPlayed] = useState<{ run: number; step: number } | null>(null);
  const land = useRef(0);
  if (anim) land.current = Math.max(...anim.land.values());
  useEffect(() => {
    if (run === null) return;
    const timers = Array.from({ length: LAST_STEP }, (_, i) => window.setTimeout(() => setPlayed({ run, step: i + 1 }), land.current + i * STAGE_STEP));
    return () => timers.forEach(window.clearTimeout);
  }, [run]);
  const step = instant || run === null || run === skipped ? LAST_STEP : played?.run === run ? played.step : 0;
  return { step, skip: () => setSkipped(run) };
}
