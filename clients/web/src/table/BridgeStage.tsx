import { useEffect, useLayoutEffect, useRef, useState, type ButtonHTMLAttributes, type ReactNode, type Ref, type RefObject } from "react";
import { assetUrl } from "../api/rest";
import type { DieDef, Roll } from "../api/types";
import type { Combatant } from "./attackPlan";
import type { Term } from "./battle";
import type { ChoiceOption } from "./choiceDice";
import type { Counter, Counters } from "./counters";
import { faceText, type RollAnim } from "./DicePanel";
import type { DiceTray, DieSpot, TrayDie } from "./diceTray";
import { Glyph } from "./glyphs";
import { paidFor, type Impact } from "./impact";
import { conditionTip, TERMS, zhName } from "./labels";
import { reducedMotion } from "./moments";
import { BEAT_MS } from "./play";
import { StageDice, type PickedDie, type useStage } from "./StageShell";
import { Word } from "./Words";
import "./bridge-stage.css";

// “指挥舱”的战斗画面。从确认到结果只有这一副：左边谁打、右边打谁、中间一块屏幕、下面一排键，位置都不变，只换屏幕里的东西。
// 攻击和检定、确认和过程共用这里的几块；算什么、问什么、提交什么仍在各自的组件里。

/**
 * 演出的节奏：骰子落定后每隔这么久一步，掷骰、抵消、出结果合起来不超过两秒半。停下来问人的在第 2 步，问完从那里接着演。
 * 有格挡要抵时出结果前多等 HOLD，看得清每个盾挡掉的是哪一点。
 */
export const BRIDGE_PACE = { gap: 340, resume: 2 };
export const HOLD = 420;
/** 新的演法：一步挨一步，从掷到减血 1.5 秒（play.ts）。 */
export const QUICK_PACE = { gap: BEAT_MS, resume: 2 };

/** 立体骰子要的那一包，桌面一开就先取、先热好，免得第一次掷骰时等它。 */
export const warmTray = (dice: DieDef[]) => void import("./diceTray").then((m) => m.diceTray()).then((t) => t.warm(dice)).catch(() => {});

/** 整副画面。above 在屏幕上方（标记和大数字），how 是“怎么算的”，点开时屏幕往上长出一截来写。 */
export function BridgeFrame({ label, box, still, calm, left, right, above, screen, how, lip, say, keys, asking, onClick, onLeave }: {
  label: string;
  box: RefObject<HTMLElement | null>;
  /** 从确认接到过程：同一副画面，不再入场一次。 */
  still?: boolean;
  /** 直接摆结果的（快速结算、跳过、翻旧记录）：标记、印和大数字都不动。 */
  calm?: boolean;
  left: ReactNode;
  right: ReactNode;
  above?: ReactNode;
  screen: ReactNode;
  how?: ReactNode;
  lip?: ReactNode;
  say?: ReactNode;
  keys?: ReactNode;
  /** 正在等自己拿主意：屏幕亮一圈，视线往下面的键走。 */
  asking?: boolean;
  onClick?: () => void;
  onLeave?: () => void;
}) {
  const [open, setOpen] = useState(false);
  return (
    <div className="modal-backdrop duel-backdrop bt-backdrop" onClick={(e) => e.target === e.currentTarget && onLeave?.()}>
      <section className={["bt", still && "still", calm && "calm", asking && "asking"].filter(Boolean).join(" ")} role="dialog" aria-modal="true" aria-label={label} tabIndex={-1} ref={box} onClick={onClick}>
        {left}
        <div className="bt-mid">
          <div className="bt-above">{above}</div>
          <div className="bt-tray">
            {open && how && <div className="bt-how" onClick={(e) => e.stopPropagation()}>{how}</div>}
            <div className="bt-screen">{screen}</div>
            <div className="bt-lip" onClick={(e) => e.stopPropagation()}>
              <button type="button" className="bt-switch" aria-expanded={open} disabled={!how} onClick={() => setOpen(!open)}>
                怎么算的
              </button>
              {lip}
            </div>
          </div>
          <div className="bt-ctl">
            <div className="bt-say">{say}</div>
            <div className="bt-keys">{keys}</div>
          </div>
        </div>
        {right}
      </section>
    </div>
  );
}

/** 牌挨打时震多重：掉一点、掉两点以上、倒下。 */
export type Blow = "tap" | "hard" | "fell";

/**
 * 一方的整张牌：图铺满，名字、武器、生命压在下面。was 是挨打以前的生命和上限，掉的那几格先亮红再灭。fate 是这一下的下场，盖个印在图上。
 * mark 是牌边上那个图形（impact.tsx）。still 是直接摆结果：负伤不先演一遍空血。
 */
export function BridgeCard({ who, foe, gear, dice, was, fate, busy, quick, blow, mark, still, children }: { who: Combatant; foe?: boolean; /** 新的演法：负伤翻面也快。 */ quick?: boolean; blow?: Blow | null; mark?: ReactNode; still?: boolean; /** 正等这一方拿主意。 */ busy?: boolean; gear?: ReactNode; /** 要掷的骰子，画成一排小色块。 */ dice?: (DieDef | undefined)[]; was?: LifeWas; fate?: string | null; children?: ReactNode }) {
  const hurt = fate === "负伤";
  return (
    <div className={["bt-card", foe && "foe", who.seat ?? "neutral", fate && !hurt && "down", busy && "busy", blow && `hit ${blow}`].filter(Boolean).join(" ")} style={who.color ? { ["--seat" as string]: who.color } : undefined}>
      {who.image ? <img src={assetUrl(who.image)} alt="" /> : <b className="bt-initial">{who.name.slice(0, 1)}</b>}
      {mark}
      {children && <div className="bt-gear">{children}</div>}
      <div className="bt-plate">
        {who.conditions.length > 0 && (
          <span className="bt-conds">
            {who.conditions.map((c) => (
              <Word key={c.id} style={{ ["--c" as string]: c.color }} tip={conditionTip(c, true)}>
                {zhName(c)}
              </Word>
            ))}
          </span>
        )}
        <strong>{who.name}</strong>
        {(gear || dice) && (
          <small>
            {gear}
            {Boolean(dice?.length) && <span className="bt-swatches">{dice!.map((d, i) => <i key={i} className="bt-swatch" style={{ background: d?.color ?? "#777" }} title={d ? zhName(d) : undefined} />)}</span>}
          </small>
        )}
      </div>
      {fate && <b className="bt-fell" aria-hidden>{fate}</b>}
      {who.max > 0 && <Life left={who.left} max={who.max} was={was ?? who} anew={hurt && !still} quick={quick} />}
      {who.strain && <Strain {...who.strain} />}
    </div>
  );
}

/** 格子一格一点，太多就画成一整条。 */
const CELLS = 16;

/** 负伤掉空以后停多久换成新一面的生命，翻面那一声也在这时候。 */
export const TURN_MS = 300;

type LifeWas = Pick<Combatant, "left" | "max">;

/** anew 是负伤翻了面：先把原来那一面掉空，停一停再换成新一面的生命，不然只看到挨了打血反而满了。 */
function Life({ left: end, max: top, was, anew, quick }: { left: number; max: number; was: LifeWas; anew: boolean; quick?: boolean }) {
  const [empty, setEmpty] = useState(false);
  useLayoutEffect(() => {
    if (!anew || reducedMotion()) return;
    setEmpty(true);
    // 从空血画出来的那一帧算起：出结论这一下正忙，慢的机器卡一帧就能把这 0.3 秒整个吞掉，只看到挨了打血反而满了。
    let t = 0;
    const frame = requestAnimationFrame(() => (t = window.setTimeout(() => setEmpty(false), quick ? TURN_MS : 1300)));
    return () => {
      cancelAnimationFrame(frame);
      window.clearTimeout(t);
      setEmpty(false);
    };
  }, [anew]);
  const [left, max] = empty ? [0, was.max] : [end, top];
  const level = left / max > 0.6 ? "high" : left / max > 0.3 ? "mid" : "low";
  return (
    <div className={`bt-life ${level}`}>
      <b>
        {left}
        <i>/{max}</i>
      </b>
      {max <= CELLS ? (
        <span className="bt-cells" aria-hidden>
          {Array.from({ length: max }, (_, i) => <i key={i} className={i < left ? "on" : i < was.left ? "lost" : undefined} />)}
        </span>
      ) : (
        <span className="bt-cells whole" aria-hidden>
          <i className="on" style={{ width: `${(left / max) * 100}%` }} />
          {/* 只画掉的这一截，掉的那一刻才挂上：早挂着的话红光在盖着的时候就亮完了。 */}
          {left < was.left && <i className="lost" style={{ left: `${(left / max) * 100}%`, width: `${((was.left - left) / max) * 100}%` }} />}
        </span>
      )}
    </div>
  );
}

/** 生命下面的一行疲劳，和台面底座上那一行一样。刚花掉、刚恢复的那几格亮一下；换了数就换一批格子，接连花两次各亮各的。 */
function Strain({ now, max }: { now: number; max: number }) {
  const seen = useRef({ now, was: now });
  if (seen.current.now !== now) seen.current = { now, was: seen.current.now };
  const { was } = seen.current;
  return (
    <div className="bt-strain">
      <Word tip={TERMS.疲劳}>疲劳</Word>
      <b>
        {now}
        <i>/{max}</i>
      </b>
      <span className="bt-cells" aria-hidden>
        {Array.from({ length: max }, (_, i) => <i key={`${now} ${i}`} className={[i < now && "on", i >= Math.min(was, now) && i < Math.max(was, now) && "fresh"].filter(Boolean).join(" ") || undefined} />)}
      </span>
    </div>
  );
}

/** 确认时屏幕里的大数。 */
export function Readout({ items, stale }: { items: { n: ReactNode; label: string; tone?: "good" | "bad" | "dim" }[]; stale?: boolean }) {
  return (
    <div className={stale ? "bt-readout stale" : "bt-readout"}>
      {items.map((x) => (
        <div key={x.label} className={x.tone}>
          <b>{x.n}</b>
          <span>{x.label}</span>
        </div>
      ))}
    </div>
  );
}

/** 一个有厚度的键。fire 是开火，power 是花电，go 是现在该按的，别的是象牙白。idle 是为什么用不上，压灰但照样能按。sent 是刚按的就是它，正等服务器回话。 */
export function Key({ tone, note, idle, sent, children, ref, ...rest }: { tone?: "fire" | "power" | "go"; note?: ReactNode; idle?: string | null; sent?: boolean; children: ReactNode; ref?: Ref<HTMLButtonElement> } & Omit<ButtonHTMLAttributes<HTMLButtonElement>, "type">) {
  return (
    <button {...rest} type="button" ref={ref} className={["bt-key", tone, idle && "idle", sent && "sent", rest.className].filter(Boolean).join(" ")}>
      <span>{children}</span>
      {(idle || note) && <small>{idle || note}</small>}
    </button>
  );
}

/** 花几点电，画在键的最前面。 */
export const Bolts = ({ n }: { n: number }) => (
  <i className="bt-bolts" title={`花 ${n} 点电`}>
    {Array.from({ length: n }, (_, i) => (
      <Glyph key={i} kind="surge" />
    ))}
  </i>
);

type Shell = ReturnType<typeof useStage>["shell"];

/** 屏幕下沿的小开关：快速结算；停下来等人选时能先看地图。 */
export function StageLip({ shell: s }: { shell: Shell }) {
  return (
    <>
      {!s.applied && s.done && (
        <button type="button" className="bt-switch" onClick={s.battle.fold}>
          看地图
        </button>
      )}
      <label className="bt-switch" title="骰子和结果一次出完">
        <input type="checkbox" checked={s.fast} onChange={(e) => s.pickFast(e.target.checked)} />
        快速结算
      </label>
    </>
  );
}

/** 看完了按的那个键。演的时候不摆，点哪儿都是跳过。 */
export const GoOn = ({ shell: s }: { shell: Shell }) =>
  s.settled ? (
    <Key tone="go" className="duel-go" ref={s.go} onClick={(e) => (e.stopPropagation(), s.next())}>
      {s.battle.review ? "关闭" : "继续"}
    </Key>
  ) : null;

/** 屏幕里的骰子。能重掷的直接点；画不了立体图时摆平面的。 */
export function TrayDice(p: { roll: Roll; dice: DieDef[]; rolling: RollAnim | null; reroll?: Map<number, ChoiceOption[]>; pick: PickedDie; sending: boolean; onResolve: (id: string) => void; empty: string }) {
  const { roll: r, rolling, reroll, pick, sending, onResolve } = p;
  const host = useRef<HTMLDivElement>(null);
  const [tray, setTray] = useState<DiceTray | "flat" | null>(null);
  const [spots, setSpots] = useState<DieSpot[]>([]);
  const [size, setSize] = useState("");
  const def = (id: string) => p.dice.find((d) => d.id === id);
  // 这一把是什么时候扔的：骰子那一包来晚了、窗口变了大小时接着演，不从头滚，才跟得上标记。
  const thrown = useRef({ token: 0, at: 0 });
  if (rolling && rolling.token !== thrown.current.token) thrown.current = { token: rolling.token, at: performance.now() };
  // 重掷、加骰的那几颗落定时各亮一下，看得出刚动的是哪颗：重掷出同一面也认得。头一把全都在滚，不用认。
  const again = useRef<RollAnim | null>(null);
  if (rolling) again.current = rolling.shot === null ? rolling : null;
  const fresh = rolling || !again.current ? [] : [...again.current.land.keys()].slice(0, 3);
  useEffect(() => {
    let live = true;
    import("./diceTray").then((m) => m.diceTray()).then(
      (t) => live && setTray(t),
      (e) => {
        console.info(`[tactable] 立体骰子画不了，改摆平面的：${e instanceof Error ? e.message : String(e)}`);
        if (live) setTray("flat");
      },
    );
    return () => {
      live = false;
    };
  }, []);
  useLayoutEffect(() => {
    if (!tray || tray === "flat") return;
    const el = host.current!;
    el.prepend(tray.canvas);
    const watch = new ResizeObserver(() => setSize(`${el.clientWidth} ${el.clientHeight}`));
    watch.observe(el);
    return () => {
      watch.disconnect();
      tray.clear();
      tray.canvas.remove();
    };
  }, [tray]);
  const faces = r.dice.map((d) => `${d.dieId}:${d.face}:${d.resultRemoved ? 1 : 0}`).join();
  useLayoutEffect(() => {
    if (!tray || tray === "flat") return;
    const list = r.dice.map((d): TrayDie => ({ def: def(d.dieId), face: d.face, side: d.pool === "attack" ? -1 : d.pool === "defense" ? 1 : 0, faded: Boolean(d.resultRemoved) }));
    setSpots(tray.show(list, rolling?.land ?? null, thrown.current.at));
  }, [tray, faces, rolling?.token, size]);

  if (tray === "flat")
    return (
      <div className="bt-dice flat">
        {(["attack", "test", "defense"] as const).map((pool) => r.dice.some((d) => d.pool === pool) && <StageDice key={pool} {...p} pool={pool} />)}
      </div>
    );
  return (
    <div className="bt-dice" ref={host}>
      {!r.dice.length && <em>{p.empty}</em>}
      {spots.map((s, i) => {
        const d = r.dice[i];
        if (!d) return null;
        const style = { left: `${s.left}%`, top: `${s.top}%`, width: `${s.width}%`, height: `${s.height}%` };
        const what = `${def(d.dieId) ? zhName(def(d.dieId)!) : "骰子"}${rolling ? "" : `：${faceText(def(d.dieId)?.faces[d.face])}`}`;
        const ways = reroll?.get(i);
        const many = ways && ways.length > 1;
        const notch = fresh.includes(i) && <i key={`n${i}`} className={i === fresh[0] ? "bt-notch" : "bt-notch more"} style={style} aria-hidden />;
        return [notch, ways ? (
          <button
            key={i}
            type="button"
            className="bt-spot duel-reroll"
            data-spot={i}
            style={style}
            disabled={sending}
            aria-pressed={many ? pick.die === i : undefined}
            aria-label={`重掷${what}`}
            title={what}
            onClick={(e) => (e.stopPropagation(), many ? pick.pick(i) : onResolve(ways[0].id))}
          />
        ) : (
          <span key={i} className="bt-spot" data-spot={i} style={style} role="img" aria-label={what} title={what} />
        )];
      })}
    </div>
  );
}

/** 一排最多画几个圆标记，再多就写“×几”。 */
const MANY = 9;

/** tip 是点开看的一句解释：头一回见电和大防御不知道是什么。 */
function Lane({ marks, name, tip }: { marks: Counter[]; name: string; tip?: string }) {
  if (!marks.length) return null;
  const on = marks.filter((m) => m.state === "on").length;
  const label = `${name} ${on}`;
  const body =
    marks.length > MANY ? (
      <>
        <i className={`bt-mark ${marks[0].kind}`}>
          <Glyph kind={marks[0].kind} />
        </i>
        <b>×{on}</b>
      </>
    ) : (
      marks.map((m, i) => (
        <i key={`${m.kind}${i}`} className={`bt-mark ${m.kind} ${m.state}`} data-die={m.die ?? undefined}>
          <Glyph kind={m.kind} />
        </i>
      ))
    );
  return tip ? (
    <Word className="bt-lane" tip={tip} label={label}>
      {body}
    </Word>
  ) : (
    <span className="bt-lane" role="img" aria-label={label}>
      {body}
    </span>
  );
}

/**
 * 屏幕上方那一排：够不够得着、几点电、几点伤害、挡住几点。符号从骰子上飞出来排好，抗电撞掉电，格挡撞掉伤害，
 * 剩下亮着的就是真打出去的。children 是最后压下来的大数字。
 */
export function CounterBoard({ roll, c, step, quick, impact, still, onPaid, children }: { roll: Roll; c: Counters; step: number; /** 新的演法：飞得快。 */ quick?: boolean; impact: Impact | null; /** 花掉的电不演。 */ still: boolean; /** 刚真花掉了电。 */ onPaid?: () => void; children?: ReactNode }) {
  const box = useRef<HTMLDivElement>(null);
  useFlights(box, step, quick ? FLY.quick : FLY.slow, impact);
  usePaid(box, roll, still, onPaid);
  const total = c.surge.length + c.damage.length + c.guard.length;
  const reach = c.range && c.range.total >= c.range.need;
  return (
    <div className={`bt-count ${total > 11 ? "small" : total > 7 ? "middle" : ""}`} ref={box}>
      {children}
      {step >= 1 && (
        <div className="bt-lanes">
          {c.range && (
            <span className="bt-reach">
              <span className={reach ? "bt-chip good" : "bt-chip bad"}>
                <Glyph kind="accuracy" />
                <span>
                  <Word tip={TERMS.距离}>距离</Word> <b>{c.range.total}</b>，需要 <b>{c.range.need}</b>
                  {!reach && <>，<span className={impact === "short" ? "bt-gap end" : "bt-gap"}>差 {c.range.need - c.range.total}</span></>}
                </span>
              </span>
            </span>
          )}
          <Lane marks={c.surge} name="电" tip={TERMS.电} />
          <Lane marks={c.damage} name="伤害" />
          <Lane marks={c.guard.filter((m) => m.kind === "dodge")} name="大防御" tip={TERMS.大防御} />
          <Lane marks={c.guard.filter((m) => m.kind === "block")} name="格挡" />
          <Lane marks={c.guard.filter((m) => m.kind === "evade")} name="抗电" />
        </div>
      )}
    </div>
  );
}

/** 斜搭上去要走完全程的几成：碰上的那一刻，声音跟着它。 */
const TOUCH = 0.36;
export const touchAt = (kind: "evade" | "block", quick: boolean) => Math.round((quick ? FLY.quick : FLY.slow)[kind] * TOUCH);

/** 飞多久：第 1 步从骰子上出来（stagger 是一个比一个晚多少，lag 是最多晚多少），第 2、3 步去抵。 */
const FLY = { slow: { out: 300, stagger: 22, lag: 180, evade: 330, block: 560, wait: 110 }, quick: { out: 210, stagger: 8, lag: 40, evade: 210, block: 230, wait: 15 } };

/**
 * 标记的飞法：第 1 步从骰子上飞出来，第 2 步抗电去找电，第 3 步格挡去找伤害。斜搭上去停一下，看得见底下挡的是哪一个，
 * 然后两个一起暗，再回到自己的位置。
 * 跳过、刷新时步子不是挨着走的，不飞。全被挡住时最后相撞的那一对多亮一会儿；大防御是白叉鼓一下，伤害同时全灭。
 */
function useFlights(box: RefObject<HTMLElement | null>, step: number, fly: typeof FLY.slow, impact: Impact | null) {
  const seen = useRef(step);
  useLayoutEffect(() => {
    const was = seen.current;
    seen.current = step;
    const el = box.current;
    if (!el || step !== was + 1 || reducedMotion()) return;
    // 上一步还没飞完就到了下一步：先落到位，不然量到的是半路上的位置。
    if (fly === FLY.quick) el.getAnimations({ subtree: true }).forEach((a) => a.finish());
    const at = (x: Element) => {
      const b = x.getBoundingClientRect();
      return { x: b.left + b.width / 2, y: b.top + b.height / 2 };
    };
    /** aside 是往右下错开多少，按标记的大小算。 */
    const move = (from: Element, to: Element, aside = 0) => {
      const [a, b, d] = [at(from), at(to), aside * to.getBoundingClientRect().width];
      return `translate(${b.x - a.x + d}px, ${b.y - a.y + d}px)`;
    };
    const marks = (name: string) => [...el.querySelectorAll<HTMLElement>(`.bt-mark.${name}`)];
    if (step === 1) {
      [...el.querySelectorAll<HTMLElement>("[data-die]")].forEach((m, i) => {
        const die = el.closest(".bt")?.querySelector(`[data-spot="${m.dataset.die}"]`);
        if (die) m.animate([{ transform: `${move(m, die)} scale(0.4)`, opacity: 0 }, { opacity: 1, offset: 0.35 }, { transform: "none", opacity: 1 }], { duration: fly.out, delay: Math.min(i * fly.stagger, fly.lag), easing: "cubic-bezier(0.2, 0.8, 0.3, 1)", fill: "backwards" });
      });
      return;
    }
    if (step === 3 && impact === "dodge") marks("dodge").forEach((m) => m.animate([{ scale: 1, easing: "ease-out" }, { scale: 1.12, offset: 0.28, easing: "cubic-bezier(0.2, 0.8, 0.3, 1)" }, { scale: 1 }], 145));
    const [guards, hit, time] = step === 2 ? [marks("evade.gone"), marks("surge.gone"), fly.evade] : step === 3 ? [marks("block.gone"), marks("damage.gone"), fly.block] : [[], [], 0];
    guards.forEach((g, i) => {
      const target = hit.at(-1 - i);
      if (!target) return;
      const hold = impact === "shield" && step === 3 && i === Math.min(guards.length, hit.length) - 1 ? 80 : 0;
      const timing = { duration: time + hold, delay: Math.min(fly.wait, (2 * fly.wait) / guards.length) * i, fill: "backwards" as const };
      const part = (k: number, held = hold) => (k * time + held) / (time + hold);
      const [lit, over] = [{ filter: "none" }, move(g, target, 0.32)];
      // 样式表里已经是暗的，不写最后一帧就落到那个样子。
      g.animate([{ ...lit, transform: "none", easing: "cubic-bezier(0.3, 0, 0.2, 1)" }, { ...lit, transform: over, offset: part(TOUCH, 0) }, { ...lit, transform: over, offset: part(0.68) }, { transform: over, offset: part(0.8) }, { transform: "none" }], timing);
      target.animate([{ ...lit, offset: 0 }, { ...lit, offset: part(0.68) }], timing);
    });
  }, [step]);
}

/** 刚花掉电的那一拍：花掉的缩一下变暗（样式表管），加到的地方亮一圈。免费的只亮，不算花掉。 */
function usePaid(box: RefObject<HTMLElement | null>, roll: Roll, still: boolean, onPaid?: () => void) {
  const seen = useRef(roll);
  useLayoutEffect(() => {
    const got = paidFor(seen.current, roll);
    seen.current = roll;
    if (!got || still || document.hidden) return;
    if (got.cost) onPaid?.();
    if (reducedMotion()) return;
    const all = (name: string) => [...box.current!.querySelectorAll<HTMLElement>(name)];
    const lit = [
      ...(got.damage ? all(".bt-mark.damage").slice(-got.damage) : []),
      // 盾从右往左穿，新穿掉的在最左边。
      ...all(".bt-mark.block.spent").slice(0, got.pierce),
      ...(got.range ? all(".bt-chip") : []),
    ];
    const ring = getComputedStyle(box.current!).getPropertyValue("--fx-gain");
    for (const el of lit) el.animate([{ outline: `4px solid ${ring}`, outlineOffset: "1px" }, { outline: "4px solid transparent", outlineOffset: "5px" }], { duration: 120, easing: "ease-in" });
  }, [roll]);
}

/** 结果：一个大数字或者三个字，下面一句话说清是谁、为什么。 */
export function Verdict({ big, word, miss, children }: { big: ReactNode; /** 是字不是数，字号小一档。 */ word?: boolean; miss?: boolean; children: ReactNode }) {
  return (
    <div className={miss ? "bt-verdict miss" : "bt-verdict"} role="status">
      <b className={word ? "word" : undefined}>{big}</b>
      <p>{children}</p>
    </div>
  );
}

/** 检定：要几个成功就摆几个空位，有一个填一个；多出来的接在后面。不全是这次掷出来的，就写清另外几个哪来的。 */
export function Successes({ have, need, terms, passed }: { have: number; need: number; terms: Term[]; /** 定了通过：要的那几个空位底下亮起来。 */ passed?: boolean }) {
  return (
    <div className="bt-lanes">
      {terms.length > 1 && <span className="bt-reach"><span className="bt-chip">{terms.map((t) => `${t.sign ?? ""} ${t.text} ${t.n}`).join(" ")}</span></span>}
      <span className="bt-lane" role="img" aria-label={`要 ${need} 个成功，有 ${have} 个`}>
        {Array.from({ length: Math.min(MANY, Math.max(have, need)) }, (_, i) => (
          <i key={i} className={["bt-mark", i < have ? "surge on" : "socket", passed && i < need && "won"].filter(Boolean).join(" ")}>
            <Glyph kind="surge" />
          </i>
        ))}
      </span>
    </div>
  );
}
