import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import type { ChoiceView, DieDef, Roll, Seat, TableView } from "../api/types";
import { roller, type Lookup } from "./attackPlan";
import type { Battle } from "./BattleStage";
import { type ChoiceOption, rerollWays, wayList } from "./choiceDice";
import { sourceBefore, sourceName } from "./choiceSource";
import { Die, faceText, type RollAnim } from "./DicePanel";
import { zhName } from "./labels";
import { reducedMotion, STAGE_STEP } from "./moments";
import { StageRow, useDuelKeys } from "./stageParts";

export const FAST_KEY = "battle-fast";

/**
 * 过程面板怎么走：骰子落定后一行行出，停在结论上，点“继续”才收起。攻击和检定共用，各自只画自己的几行。
 * onSettled 在当场看完时响一声，翻旧记录、刷新后看到的不响；calm 是没有一步步演，直接摆的结果。
 */
type Pace = { gap: number; resume: number; hold?: number };

export function useStage({ battle, roll, last, still, pace, onSettled }: {
  battle: Battle;
  roll: Roll;
  /** 一共几步。 */
  last: number;
  still: boolean;
  /** 每步隔多久；resume 是停下来问完人、结算下来以后从第几步接着演，不给就直接摆结论；hold 是出结论前再多等多久。 */
  pace?: Pace;
  onSettled: (calm: boolean) => void;
}) {
  const { anim, review } = battle;
  const [fast, setFast] = useState(() => localStorage.getItem(FAST_KEY) === "1");
  // 第一次画出来时是不是紧接着确认面板，之后不再变，免得又弹一次。
  const [joined] = useState(still);
  const { step, skip, skipped } = useSteps(anim, fast || review, last, roll.applied, pace, battle.still);
  const done = step >= last;
  const settled = roll.applied && done;
  // 当场演过来的，不是一打开就摆着结论。
  const played = useRef(false);
  if (!done) played.current = true;
  // 出结论那一刻定下来就不变：看着结论时勾上、去掉“快速结算”，不从头再演。
  const quiet = useRef<boolean | null>(null);
  const calm = (settled ? quiet.current : null) ?? (!played.current || review || fast || skipped || battle.still || reducedMotion());
  quiet.current = settled ? calm : null;
  const opened = useRef(performance.now());
  const next = () => {
    // 确认面板的主按钮就在同一个位置，双击的第二下不算。
    if (performance.now() - opened.current < 250) return;
    if (!done) skip();
    else if (roll.applied) battle.close();
  };
  const box = useRef<HTMLElement>(null);
  const go = useRef<HTMLButtonElement>(null);
  useEffect(() => box.current?.focus({ preventScroll: true }), []);
  // 画出来以前就放开，面板和地图同一帧换。
  useLayoutEffect(() => {
    if (settled && !review) battle.settle(roll);
  }, [settled]);
  useEffect(() => {
    if (!settled) return;
    go.current?.focus({ preventScroll: true });
    if (review) return;
    // 刚打开的那一刻动画还没挂上，会先当成演完了；等一下再响，挂上了就不响。
    const t = window.setTimeout(() => battle.first(roll) && !document.hidden && onSettled(calm), 30);
    return () => window.clearTimeout(t);
  }, [settled]);
  useDuelKeys(box, go, { enter: next, escape: () => (settled || review ? battle.close() : battle.fold()) });
  const pickFast = (on: boolean) => {
    localStorage.setItem(FAST_KEY, on ? "1" : "0");
    setFast(on);
  };
  // 跳过以后骰子也直接停住。
  return { step, done, settled, calm, rolling: step === 0 ? anim : null, shell: { battle, applied: roll.applied, joined, fast, /** 整副画面都不动。出结论以前只看开关，不然停下来问人时先静后动，摆着的又弹一遍。 */ flat: settled ? calm : review || fast, pickFast, done, settled, next, box, go } };
}

/** 掷骰的这一位。新的演法里 look 就是演到这一刻的桌面；旧的没有，出结论以前照开打前的画，不先露出自己挨了几点。 */
export const rollerNow = (r: Roll, look: Lookup, { motion, before }: Battle, settled: boolean) => roller(r, !motion && r.applied && !settled && before ? { ...look, view: before } : look);

/** 过程面板的外壳：底下一条是结论、快速结算和主按钮。 */
export function StageShell({ label, shell: s, end, note, miss, waiting, children }: {
  label: string;
  shell: ReturnType<typeof useStage>["shell"];
  /** 看完以后的一句结论。 */
  end: string | null;
  /** 结论下面补的一句。 */
  note?: string | null;
  miss: boolean;
  /** 停下来等对方选时写的那句。 */
  waiting: string | null;
  children: ReactNode;
}) {
  return (
    <div className="modal-backdrop duel-backdrop">
      <section className={s.joined ? "duel still" : "duel"} role="dialog" aria-modal="true" aria-label={label} tabIndex={-1} ref={s.box} onClick={() => !s.done && s.next()}>
        <div className="duel-body">{children}</div>
        <footer className="duel-foot">
          <p role="status" className={s.settled ? (miss ? "duel-end miss" : "duel-end") : "duel-wait"}>
            {s.settled ? end : s.done ? waiting : null}
            {s.settled && note && <small>{note}</small>}
          </p>
          <label className="duel-fast" title="骰子和结果一次出完">
            <input
              type="checkbox"
              checked={s.fast}
              onChange={(e) => s.pickFast(e.target.checked)}
            />
            快速结算
          </label>
          {!s.applied && s.done && (
            <button type="button" onClick={s.battle.fold}>
              看地图
            </button>
          )}
          {(!s.done || s.applied) && (
            <button type="button" className="primary duel-go" ref={s.go} onClick={(e) => (e.stopPropagation(), s.next())}>
              {s.done ? (s.battle.review ? "关闭" : "继续") : "跳过"}
            </button>
          )}
        </footer>
      </section>
    </div>
  );
}

export type Asking = {
  /** 轮到自己选的待选。 */
  mine: ChoiceView | null;
  /** 能点着重掷的骰子，各有哪几种重掷法。 */
  reroll: Map<number, ChoiceOption[]>;
  /** 重掷待选里不是点骰子的那几项（“不重掷”）。 */
  others: ChoiceOption[];
  /** 是谁或哪张牌让人选的，写在提示前面；提示里已经写着就不写。 */
  by: string | null;
  /** 等对方选时写的那句，服务器说了在等什么就照着写。 */
  waiting: string | null;
};

/** 停下来等人选的是什么。names 是面板上的两位，来源只有他们的名字、没有能力名时不用再写一遍。 */
export function asking(choice: ChoiceView | null, r: Roll, names: string[], view: TableView, name: (seat: Seat) => string): Asking {
  const mine = choice?.id ? choice : null;
  const reroll = rerollWays(mine, r);
  const onDice = new Set([...reroll.values()].flat());
  const from = choice?.source;
  const source = from && (from.ability || !names.includes(from.label)) ? sourceName(from) : null;
  const seat = choice && !mine ? view.action?.waitingFor : null;
  return {
    mine, reroll, by: sourceBefore(from, choice?.prompt),
    others: reroll.size ? (mine?.options ?? []).filter((o) => !onDice.has(o)) : [],
    waiting: seat ? `等${name(seat)}${choice!.waitText ?? "选择"}${source ? `：${source}` : ""}` : null,
  };
}

export type PickedDie = { die: number | null; ways: ChoiceOption[]; pick: (die: number) => void };

/** 一颗骰有几种重掷法（能换成别的骰）时，点它只是选中，怎么重掷在下面那一行挑，不替人决定。换了待选就重来。 */
export function usePickedDie(ask: Asking): PickedDie {
  const [picked, setPicked] = useState<{ choice?: string; die: number } | null>(null);
  const pick = (to: number) => setPicked({ choice: ask.mine?.id, die: to });
  // 只有这一颗能选时不用先点它。
  const only = ask.reroll.size === 1 ? [...ask.reroll.keys()][0] : null;
  const die = picked && picked.choice === ask.mine?.id ? picked.die : only;
  const ways = die === null ? undefined : ask.reroll.get(die);
  return ways && ways.length > 1 ? { die, ways, pick } : { die: null, ways: [], pick };
}

/** 重掷时除了点骰子还能按的：点中的那颗有几种重掷法，和不重掷。 */
export const rerollKeys = (options: ChoiceOption[], ways: ChoiceOption[], dice: DieDef[]): { id: string; text: string; way: boolean }[] => [
  ...wayList(ways, dice).map((o) => ({ ...o, way: true })),
  ...options.map((o) => ({ id: o.id, text: o.id === "finish" ? "不重掷了" : o.label, way: false })),
];

/** 重掷那一行：提示和“不重掷”，要重掷就点上面的骰子；点中的骰子有几种重掷法时也摆在这里。 */
export function RerollRow({ ask, options, ways = [], dice, hints = [], sending, onResolve }: { ask: Asking; options: ChoiceOption[]; ways?: ChoiceOption[]; dice: DieDef[]; hints?: string[]; sending: boolean; onResolve: (id: string) => void }) {
  return (
    <StageRow name="重掷">
      <p>
        {ask.by && `${ask.by}：`}
        {ask.mine!.prompt}
      </p>
      {hints.map((h) => (
        <p key={h} className="duel-hint">
          {h}
        </p>
      ))}
      <span className="duel-options">
        {rerollKeys(options, ways, dice).map((o) => (
          <button key={o.id} type="button" className={o.way ? "way" : undefined} disabled={sending} onClick={() => onResolve(o.id)}>
            {o.text}
          </button>
        ))}
      </span>
    </StageRow>
  );
}

/** 一方掷出的骰子。能重掷的直接点。 */
export function StageDice({ roll: r, pool, dice, rolling, reroll, pick, sending, onResolve, empty }: {
  roll: Roll;
  pool: Roll["dice"][number]["pool"];
  dice: DieDef[];
  rolling: RollAnim | null;
  reroll?: Map<number, ChoiceOption[]>;
  pick: PickedDie;
  sending: boolean;
  onResolve: (id: string) => void;
  /** 一颗骰子都没有时写什么。 */
  empty: string;
}) {
  return (
    <span className="duel-dice">
      {r.dice.map((d, i) => {
        if (d.pool !== pool) return null;
        const def = dice.find((x) => x.id === d.dieId);
        const die = <Die key={i} die={d} def={def} landAt={rolling?.land.get(i)} token={rolling?.token} />;
        const ways = reroll?.get(i);
        const many = ways && ways.length > 1;
        return ways ? (
          <button
            key={i}
            type="button"
            className="duel-reroll"
            disabled={sending}
            onClick={() => (many ? pick.pick(i) : onResolve(ways[0].id))}
            aria-pressed={many ? pick.die === i : undefined}
            aria-label={`重掷${def ? zhName(def) : "骰子"}，现在是${faceText(def?.faces[d.face])}`}
          >
            {die}
          </button>
        ) : (
          die
        );
      })}
      {!r.dice.some((d) => d.pool === pool) && <em>{empty}</em>}
    </span>
  );
}

/** 正在演的一遍：从第几步起，骰子要滚多久，什么时候开始的。token 是哪一次掷骰，接着演结论的是 null。 */
type Run = { token: number | null; from: number; land: number; at: number };

/**
 * 接下来演哪一遍，null 是不演、直接摆结果。掷了新的一把就从骰子演起；resume 是停下来问完人、结算下来了，从第几步补着演；
 * 直接摆出来的桌面（still）错过就错过了，不补。都不是就还演原来那一遍。
 */
export const nextRun = (run: Run | null, { token, land, resume, still, at }: { token: number | null; land: number; resume: number | null; still: boolean; at: number }): Run | null =>
  still ? null : token !== null && token !== run?.token ? { token, from: 0, land, at } : resume !== null ? { token: null, from: resume, land: 0, at } : run;

/**
 * 演到第几步。骰子滚完才开始出结果，之后每隔一会儿出一行；重掷时从骰子重新来。
 * 没有动画（刷新、重连、切走又回来、翻旧记录、减少动态效果、快速结算）就直接在最后一步。
 */
function useSteps(anim: RollAnim | null, instant: boolean, last: number, applied: boolean, pace: Pace | undefined, still: boolean) {
  const [skipped, setSkipped] = useState<Run | null>(null);
  const token = anim && anim.token !== skipped?.token && !instant && !reducedMotion() ? anim.token : null;
  const go = (from: Run | null, resume: number | null) => nextRun(from, { token, land: anim ? Math.max(...anim.land.values()) : 0, resume, still, at: performance.now() });
  // 骰子播完 anim 就清掉了，后面几行还要接着出，所以记住是哪一次。
  const [run, setRun] = useState<Run | null>(() => go(null, null));
  const [played, setPlayed] = useState<{ run: Run; step: number } | null>(null);
  const [was, setWas] = useState({ applied, last });
  const reached = !run || run === skipped ? was.last : played?.run === run ? played.step : run.from;
  // 停在那里等人的时候结算下来了：剩下的几步补着演。还没演到停下的地方就不用管，会接着往下走。
  const next = go(run, pace && applied && !was.applied && !instant && !reducedMotion() && reached >= was.last ? pace.resume : null);
  if (next !== run) setRun(next);
  if (was.applied !== applied || was.last !== last) setWas({ applied, last });
  useEffect(() => {
    if (run === null) return;
    const gone = performance.now() - run.at;
    const timers = Array.from({ length: last - run.from }, (_, i) => run.from + i + 1).map((step) =>
      window.setTimeout(() => setPlayed((p) => (p?.run === run && p.step >= step ? p : { run, step })), run.land + (step - run.from - (run.token === null ? 0 : 1)) * (pace?.gap ?? STAGE_STEP) + (step === last ? (pace?.hold ?? 0) : 0) - gone));
    return () => timers.forEach(window.clearTimeout);
  }, [run, last]);
  const step = instant || run === null || run === skipped ? last : Math.min(last, played?.run === run ? played.step : run.from);
  return { step, skip: () => setSkipped(run), skipped: run !== null && run === skipped };
}
