import { useEffect, useReducer, useRef, useState, type ReactNode } from "react";
import type { ChoiceView, Roll, Seat, SurgePreview, SurgePreviewRequest, TableView } from "../api/types";
import { IconMelee, IconRanged } from "../ui/icons";
import { playCue } from "../ui/sound";
import { Side } from "./AttackConfirm";
import { blockParts, combatant, nobody, removedDice, roller, unquoted, type Lookup } from "./attackPlan";
import { conclusion, currentBattle, damageTerms, fallOf, fateNote, foretold, hitLine, isCounted, isStaged, LAST_STEP, lifeChange, outlook, pierceOf, suffered, surgeLine, trackSeen, verdict } from "./battle";
import { Bolts, BRIDGE_PACE, type Blow, BridgeCard, BridgeFrame, CounterBoard, GoOn, HOLD, Key, QUICK_PACE, StageLip, touchAt, TrayDice, TURN_MS, Verdict } from "./BridgeStage";
import { CheckStage } from "./CheckStage";
import { optionParts, surgeCostOf, surgeEnd } from "./choiceText";
import { counters, idleSurge } from "./counters";
import type { Follower } from "./follow";
import { FxShape } from "./fx";
import { guardCue, ImpactMark, impactOf } from "./impact";
import { faceText, useRollAnimation, weaponName, type RollAnim } from "./DicePanel";
import { attributeName, sayFigure, zhName } from "./labels";
import { stills } from "./moments";
import type { Play } from "./play";
import { SIGN } from "./playMap";
import type { Skin } from "./skin";
import { asking, RerollRow, rerollKeys, rollerNow, StageDice, StageShell, usePickedDie, useStage } from "./StageShell";
import { BlockFrom, Extras, LifeBar, StageRow, Sum } from "./stageParts";
import { SurgeList, useSurgeOrder, type SurgeOrder } from "./surgeOrder";
import { Throws } from "./throws";
import { SurgeIcon } from "./UnitStats";
import { weaponLabel } from "./weapons";

export type Battle = {
  /** 摆着的那一次攻击或检定；没有就是 null。 */
  roll: Roll | null;
  /** 收成一条、让出地图的那一次。 */
  folded: Roll | null;
  /** 从历史里翻开的旧记录。 */
  review: boolean;
  anim: RollAnim | null;
  /** 新的演法：骰子和后面几步都快。 */
  motion: boolean;
  /** 这份桌面是直接摆出来的（切走错过的、撤销回来的）：结论也直接摆，不补演。 */
  still: boolean;
  /** 正在演的、和排在后面还没看的：历史里先不列，免得提前露出结果。 */
  unseen: ReadonlySet<string>;
  /** 掷骰前的桌面：目标原来的生命、打掉以前的样子都从这里拿。旧记录没有。 */
  before: TableView | null;
  close: () => void;
  fold: () => void;
  unfold: () => void;
  open: (id: string) => void;
  /** 面板出结论了：它说过的那几笔，地图和两侧头像跟着换。 */
  settle: (r: Roll) => void;
  /** 结论头一回摆出来：收起再打开、切回来直接摆着的都不是，不再响。 */
  first: (r: Roll) => boolean;
};

/**
 * 现在该摆哪一次攻击或检定。没结算完的一直摆着，结算完的摆到玩家点“继续”；进房、刷新时已经打完的不再翻出来。
 * 撤销以后这次攻击没了就跟着收起，退回没结算完的那一步就照那一步摆。
 */
export function useBattle(view: TableView, follow: Follower | null = null): Battle {
  const motion = Boolean(follow?.motion);
  const slow = useRollAnimation(motion ? NO_ROLLS : view.rolls, view.seq);
  // 在渲染里跟着桌面更新：新的攻击第一次画出来时就知道该摆哪一次，不会先闪一下别的。
  const ref = useRef<{ view: TableView; seen: ReadonlySet<string>; before: Map<string, TableView> } | null>(null);
  ref.current ??= {
    view,
    seen: new Set(view.rolls.filter((r) => isStaged(r) && r.applied).map((r) => r.id)),
    before: new Map(view.rolls.filter((r) => isStaged(r) && !r.applied).map((r) => [r.id, view])),
  };
  if (ref.current.view !== view) {
    const { view: prev, seen, before } = ref.current;
    const now = trackSeen(seen, prev, view);
    const known = new Set(prev.rolls.map((r) => r.id));
    const live = view.rolls.filter((r) => isStaged(r) && !now.has(r.id));
    ref.current = { view, seen: now, before: new Map(live.map((r) => [r.id, before.get(r.id) ?? (known.has(r.id) ? view : prev)])) };
  }
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  // 收起、翻开都记着是哪一次、打完没有：打完了或者又来一次，自己回到该看的那一份。
  const [away, setAway] = useState<string | null>(null);
  const [opened, setOpened] = useState<{ id: string; over: string | null } | null>(null);
  const now = currentBattle(view, ref.current.seen);
  const key = (r: Roll | null) => r && `${r.id} ${r.applied}`;
  const heard = useRef<string | null>(null);
  if (now && !now.applied) heard.current = null;
  const old = opened && opened.over === key(now) ? (view.rolls.find((r) => r.id === opened.id) ?? null) : null;
  const folded = !old && now && away === key(now) ? now : null;
  const roll = old ?? (folded ? null : now);
  const quick = useThrows(follow?.play ?? null, old ? null : roll, view.rolls);
  const anim = motion ? quick : slow;
  return {
    motion,
    still: stills.has(view),
    roll,
    folded,
    review: Boolean(old),
    anim: roll && anim?.rollId === roll.id ? anim : null,
    unseen: new Set([...view.rolls.filter((r) => isStaged(r) && r.applied && !ref.current!.seen.has(r.id)).map((r) => r.id), ...(now ? [now.id] : [])]),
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
    settle: (r) => {
      follow?.settle(r.id);
      redraw();
    },
    first: (r) => {
      const fresh = heard.current !== r.id && !stills.has(view);
      heard.current = r.id;
      return fresh;
    },
  };
}

const NO_ROLLS: Roll[] = [];
/** 新的演法：轮到摆哪张骰卡才滚哪张，见 throws.ts。 */
function useThrows(play: Play | null, roll: Roll | null, rolls: Roll[]): RollAnim | null {
  const [list] = useState(() => new Throws());
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  const anim = list.show(play, roll?.id ?? null, rolls);
  useEffect(() => {
    if (!anim) return;
    const t = window.setTimeout(() => {
      list.done(anim);
      redraw();
    }, Math.max(...anim.land.values()) + 100);
    return () => window.clearTimeout(t);
  }, [anim]);
  return anim;
}

/** 收起来看地图时留的一条，点了回去。 */
export function BattleStrip({ battle, look }: { battle: Battle; look: Lookup }) {
  const r = battle.folded;
  if (!r) return null;
  return (
    <button type="button" className="duel-strip" onClick={battle.unfold}>
      <span>{r.test ? `${roller(r, look).name} 做${attributeName(r.label)}检定` : `${roller(r, look).name} 攻击 ${foeOf(r, look).name}`}</span>
      <b>{r.test ? "回到检定" : "回到战斗"}</b>
    </button>
  );
}

/** 挨打的一方。被打掉的物件已经不在桌上，从开打前的桌面里找；再没有就用骰卡里记的名字。 */
const foeOf = (r: Roll, look: Lookup, before?: TableView | null) => {
  const target = r.target ?? (r.targetFigureId ? { kind: "figure" as const, id: r.targetFigureId } : null);
  const find = (view: TableView) => target && combatant(target, { ...look, view }, true);
  // 打掉的门还在图上，但已经没有生命，这里也只剩名字：物件写“摧毁”，不写“击败”。
  return find(look.view) ?? (before ? find(before) : null) ?? { ...nobody(r.targetLabel ?? "目标", null), end: target && target.kind !== "figure" ? "摧毁" : "击败" };
};

/** 答待选。nextSurgeIds 是花电一次排好的后面几项。 */
type Resolve = (optionId: string, more?: { nextSurgeIds?: string[] }) => void;

export type BattleStageProps = {
  look: Lookup;
  battle: Battle;
  /** 这一次里停下来等人选的；轮到自己时带选项。 */
  choice: ChoiceView | null;
  /** 不在骰子和电那一行上选的待选，用平常的待选区画。 */
  panel: ReactNode;
  /** 问要不要用能力时的提示：最多几点伤害、会波及谁。 */
  hints: string[];
  sending: boolean;
  onResolve: Resolve;
  /** 花电排好的一组、再加某一项，打出去会怎样。 */
  querySurge: (request: SurgePreviewRequest) => Promise<SurgePreview | null>;
  name: (seat: Seat) => string;
  /** 刚从确认面板接过来：原地变，不再弹一次。 */
  still: boolean;
  /** 指着给格挡的守卫：地图上哪几枚亮起来。 */
  onGuard: (figureIds: string[] | null) => void;
  skin?: Skin | null;
};

/** 攻击和检定的过程：骰子落定后，命中、电、伤害、目标一行行出来，停在结论上，点“继续”才收起。双方看到的是同一份。 */
export function BattleStage(p: BattleStageProps) {
  const r = p.battle.roll;
  if (!r) return null;
  return r.test ? <CheckStage {...p} key={r.id} roll={r} /> : <Stage {...p} key={r.id} roll={r} />;
}

function Stage({ look, battle, choice, panel, hints, sending, onResolve, querySurge, name, still, onGuard, skin, roll: r }: BattleStageProps & { roll: Roll }) {
  const { view, pkg } = look;
  const foe = foeOf(r, look, battle.before);
  const fell = fallOf(r, view);
  const hit = hitLine(r);
  const now = outlook(r);
  const surge = surgeLine(r);
  const damage = damageTerms(r);
  const was = battle.before && foeOf(r, { ...look, view: battle.before });
  // 打掉的物件已经不在桌上，照开打前的桌面拆。
  const blocks = r.steps ? blockParts(r.steps.modifiers, r.target, { ...look, view: battle.before ?? view }) : [];
  const blocked = r.steps?.damage.block ?? 0;
  const blockTerms = [{ n: blocked - blocks.reduce((n, b) => n + b.amount, 0), text: "掷出" }, ...blocks.map((b) => ({ sign: b.amount < 0 ? ("−" as const) : ("+" as const), n: Math.abs(b.amount), text: b.text }))];
  const fate = r.applied ? (fell ?? (r.steps?.target?.defeated ? (was ?? foe).end : null)) : null;
  const turned = fate === "负伤";
  const life = lifeChange(r, was, turned ? foe.max : undefined);
  const end = conclusion(r, foe.name, fate);
  const lost = suffered(r);
  // 牌边的图形、震动、亮圈和跟着它们的短音，只有新画面加新演法才有；旧画面、旧演法照原来的样子和原来那两声。
  const lively = Boolean(skin) && battle.motion;
  const rang = useRef(false);
  const { step, done, settled, calm, rolling, shell } = useStage({
    battle, roll: r, still,
    // “指挥舱”里停下来问人时先不抵格挡、不出结果，问完再接着演。
    last: skin && !r.applied ? BRIDGE_PACE.resume : LAST_STEP,
    pace: battle.motion ? QUICK_PACE : skin ? { ...BRIDGE_PACE, hold: r.applied && hit.hit && (r.steps?.damage.block ?? r.tally?.block ?? 0) > pierceOf(r) ? HOLD : 0 } : undefined,
    onSettled: (calm) => {
      // 直接摆结果的只响一声；挡住、落空在抵伤害那一拍响过了的（演到那里才跳过的也是），不再响。
      const guard = rang.current ? null : guardCue(impact, board);
      if (!lively) {
        if (fate) playCue("defeat");
        else if ((lost ?? damage.net ?? 0) > 0) playCue("hit");
      } else if (turned) {
        if (!calm) playCue("blow");
        playCue("wound", calm ? 0 : TURN_MS);
      } else if (fate) playCue("defeat");
      else if (lost) playCue(lost > 1 ? "blow" : "tap");
      else if (guard) playCue(guard.cue, 0, guard.loud);
      if (lively && !calm && r.steps?.others.some((o) => o.reason === "blast")) playCue("blast", BLAST_MS);
    },
  });
  const me = rollerNow(r, look, battle, settled);
  // 自己被波及的也一样：出结论才掉，掉的几格亮一下。
  const mine = useRef(me.left);
  if (!settled) mine.current = me.left;
  const jolt = (n: number | null, fell = false): Blow | null => (!lively || !settled || calm ? null : fell ? "fell" : n && n > 0 ? (n > 1 ? "hard" : "tap") : null);
  // 等人重掷时合计还没算出来，电和伤害两行先空着。
  const counted = isCounted(r);

  // 轮到我：重掷直接点骰子，电在电那一行，别的用平常的待选区。没结算完才归这个面板管。
  const ask = asking(choice, r, [me.name, foe.name], view, name);
  const surging = ask.mine?.kind === "surge";
  const pick = usePickedDie(ask);
  const left = surge.left;
  const order = useSurgeOrder(surging ? ask.mine : null, left, querySurge, view.viewOrder ?? view.seq);
  // 排好的有一项买不成了，服务器停下来重问。
  const again = surging && Boolean(ask.mine!.nextSurgeIds?.length) && "排好的有一项用不了了，重新排一下";
  // 刚按的是哪个键：等服务器回话时只有它留着一圈，答完、换了题就清掉。
  const [sent, setSent] = useState<{ choice?: string; key: string } | null>(null);
  const press = (key: string, ...answer: Parameters<Resolve>) => {
    setSent({ choice: ask.mine?.id, key });
    onResolve(...answer);
  };
  const sentKey = sending && sent?.choice === ask.mine?.id ? sent?.key : undefined;

  const board = counters(r, (d) => pkg.dice.find((x) => x.id === d.dieId)?.faces[d.face], step, left - order.left);
  // 抵伤害那一拍结果就定了：盾、白叉、断线和声音一起出；实伤等到结论、和掉血一起。
  const impact = lively && step >= 3 ? impactOf(r, board) : null;

  const weapon = weaponName(r, view, pkg);
  const armed = weapon && weaponLabel(weapon, view.zones, pkg.cards, r.weaponCardId!);
  const melee = r.measure?.ranged === false;
  useEffect(() => {
    if (calm || !lively || document.hidden) return;
    if (step === 2 && board.guard.some((x) => x.kind === "evade" && x.state === "gone")) playCue("evade", touchAt("evade", true));
    const guard = step === 3 ? guardCue(impact, board) : null;
    if (!guard) return;
    rang.current = true;
    playCue(guard.cue, guard.touch ? touchAt("block", true) : 0, guard.loud);
  }, [step]);
  const shot = lively && r.measure ? rolling?.shot : null;
  useEffect(() => {
    if (shot != null && !document.hidden) playCue(melee ? "slash" : "shot", shot - performance.now());
  }, [shot]);
  const distance = r.measure?.distance ?? null;
  const pool = (side: "attack" | "defense") => (
    <div className={side === "defense" ? "duel-pool foe" : "duel-pool"}>
      <StageDice roll={r} pool={side} dice={pkg.dice} rolling={rolling} reroll={step > 0 ? ask.reroll : undefined} pick={pick} sending={sending} onResolve={onResolve} empty={side === "defense" ? "没有防御骰" : "没有骰子"} />
      {step > 0 && <Extras items={diceNotes(r, side, look)} dice={pkg.dice} />}
    </div>
  );

  if (skin) {
    const swatch = (side: "attack" | "defense") => r.dice.filter((d) => d.pool === side).map((d) => pkg.dice.find((x) => x.id === d.dieId));
    const missed = hit.hit === false;
    const result = verdict(r, foe.name, fate);
    const mark = impact && (impact !== "spark" || settled) ? <ImpactMark key={`${r.id} ${impact}`} kind={impact} still={calm} wait={impact === "shield" ? touchAt("block", true) : 0} /> : null;
    const thinking = done && !ask.mine && ask.waiting ? view.action?.waitingFor : undefined;
    const rerolling = done && ask.reroll.size > 0;
    const notes = [...diceNotes(r, "attack", look), ...diceNotes(r, "defense", look)];
    return (
      <BridgeFrame
        label={`${me.name}攻击${foe.name}`}
        box={shell.box}
        still={shell.joined}
        calm={shell.flat}
        asking={done && Boolean(ask.mine)}
        onClick={() => !done && shell.next()}
        left={<BridgeCard who={me} was={{ left: mine.current, max: me.max }} blow={jolt(mine.current - me.left)} busy={thinking === me.seat} gear={armed ?? (melee ? "近战攻击" : "远程攻击")} dice={swatch("attack")} mark={impact === "short" ? mark : shot != null && <Muzzle key={shot} at={shot} melee={melee} />} />}
        right={
          <BridgeCard who={life ? { ...foe, left: settled ? life.after : life.before, max: settled ? life.top : life.max } : foe} was={life ? { left: life.before, max: life.max } : undefined} quick={battle.motion} still={calm} blow={jolt(lost, Boolean(fate))} mark={impact !== "short" && mark} fate={settled ? fate : null} busy={thinking === foe.seat} foe gear={swatch("defense").length ? "防御" : "没有防御骰"} dice={swatch("defense")}>
            {blocks.length > 0 && <BlockFrom parts={blocks} onPoint={onGuard} />}
          </BridgeCard>
        }
        above={
          <CounterBoard roll={r} c={board} step={step} quick={battle.motion} impact={impact} still={shell.fast || !lively} onPaid={() => playCue("spend")}>
            {settled && result && (
              <Verdict big={result.big} word={missed} miss={missed || result.big === 0}>
                {result.line}
              </Verdict>
            )}
          </CounterBoard>
        }
        screen={<TrayDice roll={r} dice={pkg.dice} rolling={rolling} reroll={done ? ask.reroll : undefined} pick={pick} sending={sending} onResolve={(id) => press(id, id)} empty="没有骰子" />}
        how={
          step > 0 && (
            <>
              <div className="duel-rows">
                {notes.length > 0 && (
                  <StageRow name="骰子">
                    <Extras items={notes} dice={pkg.dice} />
                  </StageRow>
                )}
                <StageRow name="命中">
                  {hit.text}
                  {hit.why && <p className="duel-why">{hit.why}</p>}
                </StageRow>
                {counted && (
                  <StageRow name="电" value={<Left n={order.left} />}>
                    {surge.text}
                    <Spent list={surge.spent} />
                  </StageRow>
                )}
                {blocks.length > 0 && (
                  <StageRow name="格挡" value={<>{blocked}<small className="unit">点</small></>}>
                    <Sum terms={blockTerms} />
                  </StageRow>
                )}
                {counted && damage.terms.length > 0 && (
                  <StageRow name="伤害" value={damage.net !== null && <>{damage.net}<small className="unit">点</small></>}>
                    <Sum terms={damage.terms} />
                  </StageRow>
                )}
                {settled && !missed && life && lost !== null && (
                  <StageRow name="生命" value={<><small>扣</small>{lost}<small className="unit">点</small></>}>
                    原来有 {life.before} 点{lost < damage.net! && lost >= life.before && "，扣到 0 为止"}
                  </StageRow>
                )}
              </div>
              {done && <Details lines={r.attackDetails} />}
            </>
          )
        }
        lip={<StageLip shell={shell} />}
        say={
          !done ? null : settled ? (
            <>
              {turned && <p>{life && life.after === life.top && "生命回满，"}再被击败就退出任务</p>}
              <Aftermath roll={r} look={look} lit={lively && !calm} />
            </>
          ) : rerolling ? (
            <>
              <p>
                {ask.by && `${ask.by}：`}
                {ask.mine!.prompt}
              </p>
              {[now, ...hints].map((h) => h && <small key={h}>{h}</small>)}
            </>
          ) : surging ? (
            <>
              {order.picked.length > 0 ? <SurgeList order={order} sending={sending} /> : <p>还有 {left} 点电，花在哪？</p>}
              {again ? <small>{again}</small> : !order.picked.length && now && <small>{now}</small>}
            </>
          ) : (
            !ask.mine && ask.waiting && (
              <>
                <p role="status" className="bt-wait">{ask.waiting}</p>
                {now && <small>{now}</small>}
              </>
            )
          )
        }
        keys={
          <>
            {rerolling && rerollKeys(ask.others, pick.ways, pkg.dice).map((o) => (
              <Key key={o.id} tone={o.way ? "go" : undefined} sent={sentKey === o.id} disabled={sending} onClick={() => press(o.id, o.id)}>
                {o.text}
              </Key>
            ))}
            {done && surging && (
              <span className={order.stale ? "duel-options surge stale" : "duel-options surge"}>
                {(ask.mine!.options ?? []).map((o) => {
                  const cost = surgeCostOf(o);
                  const { off, why, estimate } = order.next(o);
                  return cost === null ? (
                    order.picked.length > 0 ? (
                      <Key key={o.id} tone="go" note={<Total roll={r} order={order} end={o.label} />} sent={sentKey === o.id} disabled={sending} onClick={() => spend(order, (...answer) => press(o.id, ...answer))}>
                        就这么花
                      </Key>
                    ) : (
                      <Key key={o.id} className="pass" note={left > 0 && surgeEnd(o.label, left)} sent={sentKey === o.id} disabled={sending} onClick={() => press(o.id, o.id)}>
                        不用了
                      </Key>
                    )
                  ) : (
                    <Key key={o.id} tone="power" idle={why ?? idleSurge(o, r)} note={estimate && foretold(r, estimate)} sent={sentKey === o.id} disabled={sending || off} onClick={() => (order.add ? order.add(o.id) : press(o.id, o.id))}>
                      {cost === 0 ? <em>免费</em> : <Bolts n={cost} />}
                      {unquoted(optionParts(o, false)[1])}
                    </Key>
                  );
                })}
              </span>
            )}
            {done && ask.mine && !ask.reroll.size && !surging && <div className="duel-ask">{panel}</div>}
            <GoOn shell={shell} />
          </>
        }
      />
    );
  }

  return (
    <StageShell label={`${me.name}攻击${foe.name}`} shell={shell} end={end} note={fateNote(fate)} miss={hit.hit === false} waiting={ask.waiting}>
      <div className="duel-sides">
        <Side who={me}>
          <span className="duel-with">{armed ?? (melee ? "近战攻击" : "远程攻击")}</span>
        </Side>
        <span className="duel-mid">
          {melee ? <IconMelee size={22} /> : <IconRanged size={22} />}
          <b>{melee ? "近战" : distance === null ? "远程" : `${distance} 格`}</b>
        </span>
        <Side who={life ? { ...foe, left: settled ? life.after : life.before, max: settled ? life.top : life.max } : foe} foe />
        {pool("attack")}
        {pool("defense")}
      </div>

      <div className="duel-rows battle">
        {step > 0 && ask.reroll.size > 0 && <RerollRow ask={ask} options={ask.others} ways={pick.ways} dice={pkg.dice} hints={now ? [now, ...hints] : hints} sending={sending} onResolve={onResolve} />}
        <StageRow name="命中" shown={step >= 1} value={step >= 1 && hit.hit !== null && (hit.hit ? (r.applied ? "命中" : "打得中") : r.applied ? "未命中" : "打不中")} tone={hit.hit === false ? "bad" : "good"}>
          {step >= 1 && hit.text}
          {step >= 1 && hit.why && <p className="duel-why">{hit.why}</p>}
        </StageRow>
        <StageRow name="电" shown={step >= 2 && counted} value={step >= 2 && counted && <Left n={order.left} />}>
          {step >= 2 && counted && surge.text}
          {step >= 2 && <Spent list={surge.spent} />}
          {step >= 2 && surging && (
            <>
              {again && <p className="duel-hint">{again}</p>}
              <SurgeButtons choice={ask.mine!} roll={r} order={order} sending={sending} onResolve={onResolve} />
              {order.picked.length > 0 && <SurgeList order={order} sending={sending} />}
            </>
          )}
        </StageRow>
        <StageRow name="伤害" shown={step >= 3 && counted} value={step >= 3 && counted && damage.net !== null && <>{damage.net}<small className="unit">点</small></>}>
          {step >= 3 && counted &&
            (damage.terms.length ? (
              <Sum terms={damage.terms} />
            ) : !r.applied ? (
              "打不中就没有伤害"
            ) : (
              "没打中，不算伤害"
            ))}
        </StageRow>
        <StageRow name="目标" shown={settled} value={settled && fate} tone="bad">
          {life && (
            <>
              生命 {life.before}
              {/* 负伤换了一面，两面的上限不一样。 */}
              {settled && (turned || life.after !== life.before) && `${turned ? ` / ${life.max}` : ""} → ${life.after}`} / {settled ? life.top : life.max}
              <LifeBar left={settled && turned ? life.after : life.before} max={settled ? life.top : life.max} after={settled ? life.after : undefined} />
            </>
          )}
          {!life && settled && (r.damageSuffered != null ? `实际扣掉 ${r.damageSuffered} 点生命` : foe.name)}
          {settled && <Aftermath roll={r} look={look} />}
        </StageRow>
      </div>
      {done && ask.mine && !ask.reroll.size && !surging && <div className="duel-ask">{panel}</div>}
      {done && <Details lines={r.attackDetails} />}
    </StageShell>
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
  <i className="s-surge" title={`花 ${n} 点电`}>
    {Array.from({ length: n }, (_, i) => (
      <SurgeIcon key={i} />
    ))}
  </i>
);

/** 出手那一下，打人的这张牌朝对面的边上闪一道：地图多半被面板盖着，看得出是谁打过去的。 */
function Muzzle({ at, melee }: { at: number; melee: boolean }) {
  const [wait] = useState(() => Math.max(0, at - performance.now()));
  return (
    <svg className={melee ? "bt-muzzle slash" : "bt-muzzle"} viewBox="0 0 128 64" preserveAspectRatio="none" style={{ animationDelay: `${wait}ms` }} aria-hidden>
      <FxShape kind={melee ? "slash" : "bolt"} />
    </svg>
  );
}

/** 电花在了哪几项上。 */
const Spent = ({ list }: { list: ReturnType<typeof surgeLine>["spent"] }) =>
  list.length > 0 && (
    <ul className="duel-surges">
      {list.map((s, i) => (
        <li key={i}>
          <Cost n={s.cost} />
          {unquoted(s.label)}
        </li>
      ))}
    </ul>
  );

/** 服务器写的逐步明细，平时收着。 */
const Details = ({ lines }: { lines: Roll["attackDetails"] }) =>
  lines && lines.length > 0 && (
    <details className="roll-details">
      <summary>逐步明细</summary>
      <ol>
        {lines.map((d, i) => (
          <li key={i}>{d}</li>
        ))}
      </ol>
    </details>
  );

/** 排好的一组一次交：头一项当答案，后面几项按先后跟着。 */
const spend = ({ picked: [first, ...rest] }: SurgeOrder, onResolve: Resolve) => onResolve(first.id, { nextSurgeIds: rest.map((o) => o.id) });

/** “就这么花”下面写的：整组打出去会怎样，还放弃几点电。 */
const Total = ({ roll, order, end }: { roll: Roll; order: SurgeOrder; end: string }) => (
  <>
    {order.total && <b>{foretold(roll, order.total)}</b>}
    {order.left > 0 && <span>{surgeEnd(end, order.left)}</span>}
  </>
);

/** 花电的按钮：花几点、换什么，下面写照排好的再加它会怎样。 */
function SurgeButtons({ choice, roll: r, order, sending, onResolve }: { choice: ChoiceView; roll: Roll; order: SurgeOrder; sending: boolean; onResolve: Resolve }) {
  return (
    <span className={order.stale ? "duel-options surge stale" : "duel-options surge"}>
      {(choice.options ?? []).map((o) => {
        const cost = surgeCostOf(o);
        if (cost === null)
          return order.picked.length > 0 ? (
            <button key={o.id} type="button" className="primary pass" disabled={sending} onClick={() => spend(order, onResolve)}>
              <span>就这么花</span>
              <small>
                <Total roll={r} order={order} end={o.label} />
              </small>
            </button>
          ) : (
            <button key={o.id} type="button" className="pass" disabled={sending} onClick={() => onResolve(o.id)}>
              <span>{surgeEnd(o.label, r.steps?.surge.left)}</span>
            </button>
          );
        const { off, why, estimate } = order.next(o);
        return (
          <button key={o.id} type="button" disabled={sending || off} onClick={() => (order.add ?? onResolve)(o.id)}>
            <span>
              {cost === 0 ? <em>免费</em> : <Cost n={cost} />}
              {unquoted(optionParts(o, false)[1])}
            </span>
            {(why || estimate) && <small>{why ?? foretold(r, estimate!)}</small>}
          </button>
        );
      })}
    </span>
  );
}

/** 骰子下面的小字：多出来的骰子是谁给的，少掷的是谁拿掉的，哪颗重掷过、原来是什么。 */
function diceNotes(r: Roll, side: "attack" | "defense", look: Lookup) {
  const s = r.steps;
  if (!s) return [];
  const here = (i: number) => r.dice[i]?.pool === side;
  const def = (i: number) => look.pkg.dice.find((d) => d.id === r.dice[i].dieId);
  return [
    ...s.attackSources.filter((x) => here(x.dieIndex)).map((x) => ({ key: `s${x.dieIndex}`, dieId: r.dice[x.dieIndex].dieId, count: 1, text: x.source })),
    ...removedDice(side, s),
    ...s.rerolls.filter((x) => here(x.dieIndex)).map((x, i) => ({
      key: `r${i}`, dieId: r.dice[x.dieIndex].dieId, count: 1,
      text: `${x.source ? `${x.source}：` : ""}重掷，${faceText(def(x.dieIndex)?.faces[x.fromFace])} → ${faceText(def(x.dieIndex)?.faces[x.toFace])}`,
    })),
  ];
}

const REASON = { blast: "爆炸波及", cleave: "顺劈", effect: "效果" };
/** 爆炸比结论晚一点点：先看清打中的那个，再看波及了谁。样式里那道光的起点跟着它。 */
const BLAST_MS = 100;

/** 打完带来的别的变化：波及到谁、谁多了什么状态。 */
function Aftermath({ roll: r, look, lit }: { roll: Roll; look: Lookup; /** 当场演到这里：爆炸波及的几行一起亮一下。 */ lit?: boolean }) {
  const s = r.steps;
  if (!s || (!s.others.length && !s.conditions.length)) return null;
  return (
    <ul className="duel-after">
      {s.others.map((o, i) => (
        <li key={`o${i}`} className={lit && o.reason === "blast" ? "blast" : undefined}>
          {REASON[o.reason]}
          <svg className="duel-sign" viewBox="0 0 64 64" role="img" aria-label="：">
            <FxShape kind={SIGN[o.reason]} />
          </svg>
          {o.label} 受到 {o.damage} 点伤害
        </li>
      ))}
      {s.conditions.map((c, i) => {
        const def = look.pkg.conditions.find((x) => x.id === c.conditionId);
        return (
          <li key={`c${i}`}>
            {sayFigure(look.view.figures.find((f) => f.id === c.figureId), look.units, look.view)} {c.change === "gained" ? "获得" : "去掉"}
            <b style={{ color: def?.color }}>{def ? zhName(def) : c.conditionId}</b>
          </li>
        );
      })}
    </ul>
  );
}
