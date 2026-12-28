import { Fragment, useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import type { ContentPackage, DieDef, DieFace, Op, Roll, RollDie, RollTest, TableView, TokenDef, UnitDef } from "../api/types";
import { IconShield } from "../ui/icons";
import { useReveal } from "../ui/reveal";
import { figureFace } from "./activation";
import { hintsFor } from "./conditionHints";
import { attributeName, damageText, figureName, surgeText, zhName } from "./labels";
import { landTimes, reducedMotion } from "./moments";
import { scrollOffset } from "./scroll";
import { targetName } from "./objects";
import { SurgeIcon } from "./UnitStats";
import { surgeSets } from "./weapons";

type Props = {
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  run: (op: Op) => Promise<unknown>;
  /** 地图窄、详情开着：骰卡缩成一个按钮，点了由 onExpand 收起详情再展开（界面检查第 7 条）。 */
  compact?: boolean;
  /** 只在地图窄时给：骰卡要展开（点了缩成的按钮、打开自由掷骰）时先让详情收起。 */
  onExpand?: () => void;
  /** 变成 true 时把摆着的骰卡收起来（地图窄、正要在图上点落点），之后照样能点开。 */
  fold?: boolean;
  /** 收起后的按钮放到这里（地图窄时在状态条里），没有就留在地图右下角。 */
  slot?: HTMLElement | null;
};

/** 骰面上的符号，用小图标加数量画出来；有 label 的直接显示 label。 */
const sym = {
  damage: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <path d="M8 1l1.6 4 4.2-1.4-2.6 3.6L15 9l-4.2.5.8 4.3L8 11.4 4.4 13.8l.8-4.3L1 9l3.8-1.8L2.2 3.6 6.4 5z" fill="currentColor" />
    </svg>
  ),
  surge: <SurgeIcon />,
  block: <IconShield size={12} />,
  evade: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <path d="M3 11c1.5-5 7-7 10-4M13 7V3.5M13 7H9.5" stroke="currentColor" strokeWidth="1.8" fill="none" strokeLinecap="round" />
    </svg>
  ),
  dodge: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <circle cx="8" cy="8" r="5.5" stroke="currentColor" strokeWidth="1.8" fill="none" />
      <path d="M4.2 11.8 11.8 4.2" stroke="currentColor" strokeWidth="1.8" />
    </svg>
  ),
};

/** 符号的中文名，和术语表、日志里的叫法一致。dodge 是整次攻击落空，叫“闪避成功”，和 evade（闪避，抵涌动）分开。 */
const symName = { damage: "伤害", surge: "涌动", accuracy: "精度", block: "格挡", evade: "闪避", dodge: "闪避成功" } as const;

/** 一个骰面写成一句话，放在骰子的悬停提示里，比如“精度 3、伤害 2”。 */
function faceText(face: DieFace | undefined) {
  if (!face) return "未知面";
  if (face.label) return face.label;
  const parts = (["accuracy", "damage", "surge", "block", "evade"] as const).filter((k) => face[k]).map((k) => `${symName[k]} ${face[k]}`);
  if (face.dodge) parts.push(symName.dodge);
  return parts.join("、") || "空白面";
}

function FaceView({ face }: { face: DieFace | undefined }) {
  if (!face) return <span className="face-blank">?</span>;
  if (face.label) return <span className="face-label-text">{face.label}</span>;
  const parts: React.ReactNode[] = [];
  if (face.accuracy) parts.push(<b key="a" className="acc">{face.accuracy}</b>);
  (["damage", "surge", "block", "evade", "dodge"] as const).forEach((k) => {
    const n = face[k] ?? 0;
    for (let i = 0; i < n; i++) parts.push(<i key={`${k}${i}`} className={`s-${k}`}>{sym[k]}</i>);
  });
  return parts.length ? <>{parts}</> : <span className="face-blank">·</span>;
}

/** 待选按钮里的小骰子（#200 重掷）：颜色加现在的骰面，和骰卡上那颗一个样子，不用去对“第几面”。 */
export function DieChip({ die, def }: { die: RollDie; def: DieDef | undefined }) {
  return (
    <span
      className={["die-face", "die-chip", isLight(def?.color) && "light"].filter(Boolean).join(" ")}
      style={{ ["--die" as string]: def?.color ?? "#777" }}
      title={def ? `${zhName(def)}：${faceText(def.faces[die.face])}` : undefined}
    >
      <span className="die-symbols">
        <FaceView face={def?.faces[die.face]} />
      </span>
    </span>
  );
}

// ---------- 掷骰动画 ----------

/** 落定前这么久就换成服务器给的面，最后一下小弹跳时看得清结果。 */
const SETTLE = 150;
/** 翻滚途中换面的间隔。 */
const FLASH_EVERY = 70;

/** 骰子翻滚：从上方落下、转着弹两下停住。只动 transform 和透明度，不影响布局和点击。落下段加速、弹起段减速。 */
const TUMBLE: Keyframe[] = [
  { transform: "translateY(-16px) rotate(-170deg) scale(0.7)", opacity: 0.35, offset: 0, easing: "ease-in" },
  { transform: "translateY(2px) rotate(-70deg) scale(1)", opacity: 1, offset: 0.32, easing: "ease-out" },
  { transform: "translateY(-9px) rotate(28deg)", offset: 0.52, easing: "ease-in" },
  { transform: "translateY(1px) rotate(-10deg)", offset: 0.7, easing: "ease-out" },
  { transform: "translateY(-3px) rotate(4deg)", offset: 0.84, easing: "ease-in" },
  { transform: "none", offset: 1 },
];

/** 浅色骰子（白、黄）上的彩色符号看不清，改用深色。 */
function isLight(color: string | undefined) {
  const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(color ?? "");
  if (!m) return false;
  const [r, g, b] = m.slice(1).map((h) => parseInt(h, 16) / 255);
  return 0.299 * r + 0.587 * g + 0.114 * b > 0.62;
}

/**
 * 这次要播的动画：哪一次掷骰，里面哪几颗骰子（下标）在第几毫秒落定。token 每次不同，连着重掷同一颗也会重播。
 * addedTo 只有往已有的掷骰里加骰时才有，是加到了哪一排。
 */
type RollAnim = { rollId: string; token: number; land: Map<number, number>; addedTo?: RollDie["pool"] };

/** 自己点＋往哪张卡的哪一排加过骰。 */
type Picked = { id: string; pool: RollDie["pool"] };

/** 正在播的是自己点＋加的骰子就给这次动画的 token，不是给 0。对方加到别的排、重掷、新掷骰、已经结算的都不算。 */
export function ownAdd(anim: RollAnim | null, roll: Roll | undefined, picked: Picked | null): number {
  if (!anim || !roll || roll.applied || anim.rollId !== roll.id) return 0;
  return picked?.id === roll.id && picked.pool === anim.addedTo ? anim.token : 0;
}

const dieSig = (d: RollDie) => `${d.dieId}:${d.face}:${d.rerolled ? 1 : 0}`;

/**
 * 找出这份桌面里刚掷出来的骰子：新的掷骰、重掷、加骰。结果都是服务器定的，这里只决定播不播动画。
 * 只认紧接着上一份桌面的那一步（序号正好加 1）：第一次打开、刷新、断线重连拿到的整份桌面，里面的结果都当旧的，不播。
 * 每一步操作只改一次掷骰，找到一处就够。
 */
function useRollAnimation(rolls: Roll[], seq: number) {
  const seen = useRef<{ seq: number; dice: Map<string, string[]> } | null>(null);
  const [anim, setAnim] = useState<RollAnim | null>(null);
  // 布局阶段比较：新骰子第一次画出来之前就进入翻滚，不会先闪一下结果。
  useLayoutEffect(() => {
    const prev = seen.current;
    seen.current = { seq, dice: new Map(rolls.map((r) => [r.id, r.dice.map(dieSig)])) };
    if (!prev || seq !== prev.seq + 1 || reducedMotion()) return;
    for (const r of rolls) {
      const before = prev.dice.get(r.id);
      const now = r.dice.map(dieSig);
      let fresh: number[] = [];
      let addedTo: RollDie["pool"] | undefined;
      if (!before) {
        if (r.seq === seq) fresh = now.map((_, i) => i);
      } else if (now.length > before.length && before.every((s, i) => s === now[i])) {
        fresh = now.slice(before.length).map((_, i) => before.length + i);
        addedTo = r.dice.at(-1)!.pool;
      } else if (now.length === before.length) {
        // 重掷会把 rerolled 置真；撤销第一次重掷时它变回假，不算新掷。
        fresh = now.flatMap((s, i) => (s !== before[i] && r.dice[i].rerolled ? [i] : []));
      }
      if (!fresh.length) continue;
      const land = landTimes(fresh.length);
      setAnim({ rollId: r.id, token: seq, land: new Map(fresh.map((d, i) => [d, land[i]])), addedTo });
      console.debug(`[tactable] 第 ${seq} 步掷出 ${fresh.length} 颗骰子，播动画`);
      return;
    }
  }, [rolls, seq]);
  // 播完就清掉，之后的重绘不再重播。
  useEffect(() => {
    if (!anim) return;
    const t = window.setTimeout(() => setAnim(null), Math.max(...anim.land.values()) + 100);
    return () => window.clearTimeout(t);
  }, [anim]);
  return anim;
}

function Die({
  die,
  def,
  landAt,
  token,
  onReroll,
  onRemove,
  disabled,
}: {
  die: RollDie;
  def: DieDef | undefined;
  /** 在播动画时：第几毫秒落定。 */
  landAt: number | undefined;
  token: number | undefined;
  onReroll: () => void;
  onRemove: () => void;
  disabled: boolean;
}) {
  const ref = useRef<HTMLSpanElement>(null);
  // 翻滚途中显示的面；null 时显示服务器给的面。
  const [flash, setFlash] = useState<number | null>(null);
  // 只按这次动画（落定时刻和 token）重播；骰子定义跟着内容包，播放途中不会变。
  useLayoutEffect(() => {
    if (landAt === undefined) return;
    const motion = ref.current?.animate(TUMBLE, { duration: landAt });
    // 从随机一面开始按顺序闪过这颗骰子的各个面。
    const n = def?.faces.length ?? 0;
    let k = Math.floor(Math.random() * n);
    let tick: number | undefined;
    if (n > 1) {
      setFlash(k);
      tick = window.setInterval(() => setFlash((k = (k + 1) % n)), FLASH_EVERY);
    }
    const stop = window.setTimeout(() => {
      window.clearInterval(tick);
      setFlash(null);
    }, landAt - SETTLE);
    return () => {
      window.clearInterval(tick);
      window.clearTimeout(stop);
      motion?.cancel();
      setFlash(null);
    };
  }, [landAt, token]);
  const shown = def?.faces[flash ?? die.face];
  const name = def ? zhName(def) : die.dieId;
  // 触屏第一下只把按钮露出来，第二下才重掷或去掉。
  const [tools, bindTools] = useReveal(true);
  return (
    <span
      ref={ref}
      {...bindTools}
      className={["die-face", die.rerolled && "rerolled", die.resultRemoved && "removed", isLight(def?.color) && "light"].filter(Boolean).join(" ")}
      style={{ ["--die" as string]: def?.color ?? "#777" }}
      title={flash === null ? `${name}：${faceText(shown)}${die.rerolled ? "（重掷过）" : ""}${die.resultRemoved ? "，结果已移除" : ""}` : name}
    >
      <span className="die-symbols">
        <FaceView face={shown} />
      </span>
      {!disabled && tools && (
        <span className={`die-tools ${tools}`}>
          <button title="重掷这颗" onClick={onReroll}>
            ⟳
          </button>
          <button title="去掉这颗" onClick={onRemove}>
            ×
          </button>
        </span>
      )}
    </span>
  );
}

/** 汇总和结论在骰子都落定后淡入，先看骰子滚、再看结果；淡入期间照样能点。 */
function Reveal({ after, token, className, children }: { after: number | undefined; token: number | undefined; className: string; children: React.ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    if (after === undefined) return;
    const a = ref.current?.animate([{ opacity: 0 }, { opacity: 0, offset: after / (after + 200) }, { opacity: 1 }], { duration: after + 200 });
    return () => a?.cancel();
  }, [after, token]);
  return (
    <div ref={ref} className={className}>
      {children}
    </div>
  );
}

/** 贴在骰卡顶上的标题有多高：它盖住的那一截不算看得见。 */
const headOf = (panel: HTMLElement) => panel.querySelector<HTMLElement>(".roll-card header")?.offsetHeight ?? 0;

/** 把骰卡里的一块滚进看得见的地方，已经露全就不动。骰卡在面板或外面那层里滚，两层都看一眼；不用 scrollIntoView，免得连整页一起滚。 */
function reveal(panel: HTMLElement, el: HTMLElement) {
  for (const box of [panel, panel.parentElement]) {
    if (!box) continue;
    const { top, bottom } = box.getBoundingClientRect();
    box.scrollTop += scrollOffset(el.getBoundingClientRect(), { top: box === panel ? top + headOf(panel) : top, bottom });
  }
}

/**
 * 把骰卡的结果滚进看得见的地方。两行合计和结论放得下就一起露出来，放不下只保证结论。骰子还在滚就回到顶上看骰子。
 */
function showResult(panel: HTMLElement | null, rolling: boolean) {
  const outer = panel?.parentElement;
  const result = panel?.querySelector<HTMLElement>(".roll-result");
  if (!panel || !outer) return;
  if (rolling) return void (panel.scrollTop = outer.scrollTop = 0);
  if (!result) return;
  const room = Math.min(panel.clientHeight - headOf(panel), outer.clientHeight);
  reveal(panel, result.offsetHeight <= room ? result : (result.querySelector<HTMLElement>(".verdict") ?? result));
}

/** 给骰池加一颗：能加的颜色在骰子下面单独占一行。不做浮层，骰卡自己会滚，弹出去的会被裁掉（RG-028）。 */
export function AddMenu({ dice, onPick }: { dice: DieDef[]; onPick: (id: string) => void }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const panel = ref.current?.closest<HTMLElement>(".dice-panel");
    if (panel) reveal(panel, ref.current!);
  }, []);
  return (
    <div className="add-menu" ref={ref}>
      {dice.map((d) => (
        <button key={d.id} className="die-add" style={{ ["--die" as string]: d.color }} onClick={() => onPick(d.id)}>
          {zhName(d)}
        </button>
      ))}
    </div>
  );
}

// ---------- 面板 ----------

export function DicePanel({ view, pkg, units, run, compact, onExpand, fold, slot }: Props) {
  const [tray, setTray] = useState<string[]>([]);
  const [trayOpen, setTrayOpen] = useState(false);
  // 点开的历史记录；记下当时最新的是哪一次，来了新的掷骰就自动换回最新的。
  const [expanded, setExpanded] = useState<{ id: string; under: string } | null>(null);
  // 换了行动的棋子就算看完了：点开的历史收起，骰卡回到平常的自动收起。
  useEffect(() => setExpanded(null), [view.activation?.figureId, view.activation?.groupId]);
  const anim = useRollAnimation(view.rolls, view.seq);
  const dice = new Map(pkg.dice.map((d) => [d.id, d]));
  const tokenDefs = new Map(pkg.tokens.map((t) => [t.id, t]));
  const seated = view.you !== null;
  const recent = view.rolls.slice(-6).reverse();
  const latest = recent[0];
  // 待选带了骰卡 ID（#330）就摆这张：嵌套攻击打完、原攻击续跑时，它可能比最近几次掷骰都早，所以到完整列表里找。
  const choiceRollId = view.action?.choice?.rollId;
  const choiceRoll = choiceRollId ? view.rolls.find((r) => r.id === choiceRollId) : undefined;
  const anchor = choiceRoll ?? latest;
  const rolls = choiceRoll && !recent.includes(choiceRoll) ? [...recent, choiceRoll] : recent;
  // 点开的历史记在当时摆着的那张卡下面；摆的卡换了（新掷骰、待选换卡）就回到摆的卡。
  // 待选指着骰卡时固定摆它：状态条上的重掷、付疲劳都在改这张，换成旧记录就对不上了。历史这时只看标题和结论。
  const open = !choiceRoll && expanded?.under === anchor?.id ? expanded : null;
  const shown = (open && rolls.find((r) => r.id === open.id)) || anchor;

  // 结算完的攻击，等别的棋子开始行动就收起来，不留在地图上挡视线；历史在日志里。
  // 自动攻击打完最后一个行动，服务器当场结束这枚的行动：同组等选下一枚、两组之间，骰卡都先留着。
  // 收起过的就一直收着：后来那枚走完、整组结束，不再把旧战果翻出来（审计 TAU-019）。待选指着的卡一直摆着。
  const actingId = view.activation?.figureId ?? null;
  const movedOn = Boolean(latest?.applied && actingId && actingId !== latest.attackerFigureId);
  const [doneRoll, setDoneRoll] = useState<string | null>(null);
  useEffect(() => {
    if (movedOn && latest) setDoneRoll(latest.id);
  }, [movedOn, latest]);
  // 换了回合或进了状态阶段（这次掷骰之后日志里有“进入第 N 回合”“进入状态阶段”），或者分出了胜负，上一轮的战果也收起：
  // 新回合开头、状态阶段摆增援、结局画面都不再被旧骰卡挡住。
  // 日志的 seq 和掷骰的 seq 是同一个操作序号；这里认的是服务器写的回合切换那句话，措辞改了这条就退回到原来的收法。
  // 用 >=：最后一次攻击用完行动时，服务器在同一个操作里结束激活、进状态阶段，两边序号相同。
  const roundTurned = Boolean(latest && view.log.some((l) => l.seq >= latest.seq && !l.undone && /进入第 \d+ 回合|进入状态阶段/.test(l.text)));
  const over = view.action?.phase === "ended";
  const stale = !choiceRoll && latest && (movedOn || doneRoll === latest.id || roundTurned || over) && !open;
  // 地图窄时自己收起的那张骰卡：记下是哪张，来了新的掷骰就换成新卡照常展开。
  const [folded, setFolded] = useState<string | null>(null);
  useLayoutEffect(() => {
    if (fold && shown) setFolded(shown.id);
    // 只在开始点落点的那一刻收一次。
  }, [fold]);
  const card = Boolean(shown && !stale);
  const small = (!card && !trayOpen) || ((compact || (folded !== null && folded === shown?.id)) && !choiceRoll);
  // 骰子落定、结算完、点开历史：结论露在外面，不用自己上下滑着找。
  const panelRef = useRef<HTMLElement>(null);
  const rolling = shown !== undefined && anim?.rollId === shown.id;
  // 自己点＋加的骰子，从落下到落定都留在那一排，好接着加，不回顶上也不去结论。连着加时 token 会变，每颗都重看一眼。
  const picked = useRef<Picked | null>(null);
  const adding = ownAdd(anim, shown, picked.current);
  const stayed = useRef(false);
  useEffect(() => {
    // 落定时动画已经清掉，靠上一次记的认出这是自己加的那颗。
    const stay = rolling ? adding > 0 : stayed.current && !shown?.applied;
    stayed.current = adding > 0;
    if (small) return;
    if (stay) {
      // 骰子多了会把＋挤到下一行，露全就行；落定时不再动，免得和玩家自己的滚动抢。
      const plus = panelRef.current?.querySelector<HTMLElement>(`.roll-pool.${picked.current?.pool} .die-plus`);
      if (rolling && plus) reveal(panelRef.current!, plus);
      return;
    }
    // 等到下一帧：新掷骰刚出来时动画还没挂上，紧接着会改成 rolling，那时先看骰子。
    const t = requestAnimationFrame(() => showResult(panelRef.current, rolling));
    return () => cancelAnimationFrame(t);
  }, [small, rolling, adding, shown?.id, shown?.applied]);
  if (small) {
    const toggle = (
      <div className="dice-dock">
        <button
          className="dice-toggle"
          disabled={!card && (!seated || Boolean(view.action?.choice))}
          onClick={() => {
            setFolded(null);
            if (!card) setTrayOpen(true);
            onExpand?.();
          }}
          title={card ? "展开骰卡" : "自由掷骰"}
        >
          {sym.damage}
          {card ? "骰卡" : "掷骰"}
        </button>
      </div>
    );
    return slot ? createPortal(toggle, slot) : toggle;
  }

  return (
    <section className="dice-panel" ref={panelRef}>
      {/* 地图窄时骰卡占半个地图，能收成一个按钮（样式表只在地图窄时显示它）。 */}
      {shown && (
        <button className="ghost dice-fold" title="收起骰卡" onClick={() => setFolded(shown.id)}>
          收起
        </button>
      )}
      {shown && (
        <RollCard
          key={shown.id}
          roll={shown}
          anim={anim?.rollId === shown.id ? anim : null}
          view={view}
          pkg={pkg}
          dice={dice}
          units={units}
          tokenDefs={tokenDefs}
          run={run}
          seated={seated}
          onAdd={(pool) => (picked.current = { id: shown.id, pool })}
        />
      )}
      {rolls.length > 1 && (
        <ol className="roll-history">
          {rolls
            .filter((r) => r !== shown)
            .map((r) => (
              <li key={r.id}>
                <button disabled={Boolean(choiceRoll)} onClick={() => (setFolded(null), setExpanded({ id: r.id, under: anchor.id }))}>
                  <i className={`seat-tick ${r.seat}`} />
                  {rollTitle(r, view, units, tokenDefs)}
                  {r.tally && !settling(r) && <b className={r.tally.hit === false ? "miss" : undefined}>{r.tally.hit === false ? "未命中" : historyDamage(r, r.tally.netDamage)}</b>}
                  {r.test && !settling(r) && <b className={r.test.passed ? "pass" : "miss"}>{r.test.passed ? "通过" : "没过"}</b>}
                </button>
              </li>
            ))}
        </ol>
      )}
      <div className="tray">
        {trayOpen ? (
          <>
            <div className="tray-pool">
              {tray.map((id, i) => (
                <button key={i} className="die-chip" style={{ ["--die" as string]: dice.get(id)?.color }} onClick={() => setTray((t) => t.filter((_, j) => j !== i))}>
                  {dice.has(id) ? zhName(dice.get(id)!) : id}
                </button>
              ))}
            </div>
            <div className="tray-options">
              {pkg.dice.map((d) => (
                <button key={d.id} className="die-add" style={{ ["--die" as string]: d.color }} onClick={() => setTray((t) => [...t, d.id])}>
                  +{zhName(d)}
                </button>
              ))}
            </div>
            <div className="tray-actions">
              <button onClick={() => (setTrayOpen(false), setTray([]))}>收起</button>
              <button
                className="primary"
                disabled={tray.length === 0 || Boolean(view.action?.choice)}
                onClick={() => {
                  setExpanded(null);
                  void run({ type: "dice.roll", dice: tray });
                }}
              >
                掷 {tray.length || ""}
              </button>
            </div>
          </>
        ) : (
          <button className="dice-toggle" disabled={!seated || Boolean(view.action?.choice)} onClick={() => setTrayOpen(true)}>
            {sym.damage}
            自由掷骰
          </button>
        )}
      </div>
    </section>
  );
}

/**
 * 这次攻击用的武器牌名。骰卡只带房间牌实例编号，到卡区里找这张牌再取牌名。
 * 武器牌在英雄卡区，双方都看得见，所以两边写的一样；牌已经不在场上时就不写。
 */
function weaponName(r: Roll, view: TableView, pkg: ContentPackage) {
  if (!r.weaponCardId) return null;
  const card = view.zones.flatMap((z) => z.cards).find((c) => c.id === r.weaponCardId);
  const def = card?.defId ? pkg.cards.find((d) => d.id === card.defId) : undefined;
  return def ? zhName(def) : null;
}

function rollTitle(r: Roll, view: TableView, units: Map<string, UnitDef>, tokenDefs: Map<string, TokenDef>) {
  const a = view.figures.find((f) => f.id === r.attackerFigureId);
  if (r.kind === "test") {
    // 检定对着门、标记物或区域时把对象带上，玩家一眼知道是在开哪扇门、哪台终端；对自己的检定不重复写名字。
    const on = r.target && !(r.target.kind === "figure" && r.target.id === r.attackerFigureId) ? targetName(r, view, units, tokenDefs) : null;
    return `${figureName(a, units)} ${attributeName(r.label)}检定${on ? ` · ${on}` : ""}`;
  }
  if (r.kind !== "attack") return r.label ?? "自由掷骰";
  return `${figureName(a, units)} → ${targetName(r, view, units, tokenDefs)}`;
}

/** 一项汇总：图标、中文名、数字，后面可以跟一句括号里的补充。 */
function Stat({ k, n, note, warn }: { k: keyof typeof symName; n?: number; note?: string; warn?: boolean }) {
  return (
    <span className={`stat s-${k}${warn ? " warn" : ""}`}>
      {k !== "accuracy" && sym[k]}
      {symName[k]}
      {n !== undefined && <b>{n}</b>}
      {note && <small>（{note}）</small>}
    </span>
  );
}

/**
 * 服务器还在结算这次掷骰：检定和自动攻击的效果待选（重掷、修正、花涌动）没处理完，骰面和数字还会变。
 * 这时照常显示骰面和汇总，只是先不写结论。检定结算完一定是 applied（旧记录也是）。
 * 手动攻击要玩家自己点结算，结论按当前骰面算给玩家参考，照常显示。
 */
function settling(r: Roll) {
  return !r.applied && (r.kind === "test" || Boolean(r.automatic));
}

/**
 * 自动攻击结算完主目标实际承受的伤害（#374）。目标剩的生命不够扣、效果把伤害置零或改成疲劳时，和 tally.netDamage 不同，
 * 怎么来的看结算明细。没结算完、手动攻击和旧记录没有这项，返回 undefined。
 */
function suffered(r: Roll) {
  return r.automatic && r.applied && r.damageSuffered != null ? r.damageSuffered : undefined;
}

/** 历史摘要一行放不下两个数，只写实际扣的；和结算量不同时换个说法，对得上战报那句。 */
function historyDamage(r: Roll, net: number) {
  const real = suffered(r) ?? net;
  return real === net ? `${net} 伤害` : `实际扣 ${real}`;
}

/** 命中要的精度：效果提高了门槛（#765）就按服务器给的 requiredAccuracy，否则就是目标距离。 */
function neededAccuracy(r: Roll) {
  return r.requiredAccuracy ?? r.measure?.distance ?? null;
}

/** 精度那一项的说明。门槛和距离不同时两个数都写：地图上量的仍是距离，多出来的是效果加的。 */
function accuracyNote(r: Roll, accuracy: number) {
  const d = r.measure?.distance;
  const need = neededAccuracy(r);
  if (need == null) return "距离未知";
  const head = r.requiredAccuracy != null && r.requiredAccuracy !== d ? `${d == null ? "" : `目标 ${d} 格，`}要 ${need} 格` : `目标 ${need} 格`;
  return accuracy >= need ? `${head}，够得到` : `${head}，差 ${need - accuracy} 格`;
}

/** 攻击的结论，一句话。 */
function verdictText(r: Roll) {
  const t = r.tally!;
  const need = neededAccuracy(r);
  if (t.hit === false && r.missReason === "effect") return "未命中：效果使攻击失手";
  if (t.hit === false && t.dodge > 0) return "未命中：防御方闪避成功";
  if (t.hit === false) return need != null ? `未命中：精度差 ${need - t.accuracy} 格` : "未命中";
  if (t.netDamage > 0) return damageText(t.netDamage, suffered(r) ?? t.netDamage);
  return t.damage > 0 ? "命中，但伤害被格挡完了" : "命中，没有伤害";
}

/**
 * 这一击把目标打成了什么样：服务器在同一个操作里写“某某 负伤”“某某 退出”“击败 某某，移出地图”。
 * 骰卡结论后面跟上这两个字，不用再去日志里找；措辞对不上就不写，结论照旧。
 */
function fallOf(r: Roll, view: TableView) {
  const name = (r.targetFigureId && view.figures.find((f) => f.id === r.targetFigureId)?.label) || r.targetLabel;
  if (!name) return null;
  for (const l of view.log) {
    if (l.seq !== r.seq || l.undone) continue;
    if (l.text === `${name} 负伤`) return "负伤";
    if (l.text === `${name} 退出`) return "退出";
    if (l.text.startsWith(`击败 ${name}，`)) return "击败";
  }
  return null;
}

function RollCard(p: {
  roll: Roll;
  anim: RollAnim | null;
  view: TableView;
  pkg: ContentPackage;
  dice: Map<string, DieDef>;
  units: Map<string, UnitDef>;
  tokenDefs: Map<string, TokenDef>;
  run: Props["run"];
  seated: boolean;
  /** 点＋选了颜色，往哪一排加。 */
  onAdd: (pool: RollDie["pool"]) => void;
}) {
  const { roll: r, dice, units, anim } = p;
  const [adjusting, setAdjusting] = useState(false);
  // 自动攻击（B 包）由服务器结算：骰面、重掷、涌动都已定，只展示结果，不给加骰、改值和结算按钮；要选的在状态条下的待选区。
  // 有待选时（检定付疲劳逐颗重掷、攻击重掷等）也锁住：只在状态条上选，免得边选边改骰。等对方选时同样锁。
  const locked = !p.seated || r.applied || Boolean(r.automatic) || Boolean(p.view.action?.choice);
  const op = (o: Omit<Op, "type"> & { type: string }) => void p.run({ rollId: r.id, ...o });
  const attacker = p.view.figures.find((f) => f.id === r.attackerFigureId);
  // 英雄用手上武器的涌动，没有武器的按当前这一面；遭遇战附了专属升级牌的用牌上换的涌动（#1056）。
  const unit = attacker ? figureFace(units.get(attacker.unitDefId), attacker, p.view, p.pkg) : undefined;
  const surges = unit ? surgeSets(unit, r.weaponCardId) : [];
  const t = r.tally;
  const fall = r.kind === "attack" ? fallOf(r, p.view) : null;
  const pools = r.kind === "attack" ? (["attack", "defense"] as const) : r.kind === "test" ? (["test"] as const) : (["free"] as const);
  const [adding, setAdding] = useState<"attack" | "defense" | "free" | "test" | null>(null);
  // 骰子都落定的时刻：汇总和结论这时再淡入。
  const settled = anim ? Math.max(...anim.land.values()) : undefined;
  const m = r.measure;
  const ranged = m?.ranged !== false;
  // 只有占多格的棋子和物件才需要说瞄准哪一格；单格目标写了也是重复。
  // 新记录自带 targetMultiCell（目标打掉、刷新后也在）；没有 targetLabel 的旧记录才按当前桌面推断。
  const targetFigure = r.targetFigureId ? p.view.figures.find((f) => f.id === r.targetFigureId) : undefined;
  const targetObject = r.target?.kind === "token" ? r.target.id : null;
  const bigTarget =
    r.targetMultiCell === true ||
    (!r.targetLabel &&
      (Boolean(targetFigure && targetFigure.w * targetFigure.h > 1) || p.view.tokens.some((t) => targetObject && t.attackTargetId === targetObject)));
  const weapon = r.kind === "attack" ? weaponName(r, p.view, p.pkg) : null;

  return (
    <div className={`roll-card ${r.seat}`}>
      <header>
        <i className={`seat-tick ${r.seat}`} />
        <strong>{rollTitle(r, p.view, units, p.tokenDefs)}</strong>
        {/* 用的武器写在距离前面；名字太长时只截武器名，距离和视线照常显示。 */}
        {(weapon || (m && (!ranged || !m.los))) && (
          <span className="roll-measure">
            {weapon && (
              <span className="roll-weapon" title={weapon}>
                {weapon}
              </span>
            )}
            {m && !ranged && `近战，相距 ${m.distance ?? "?"} 格`}
            {m && !m.los && <em>无视线</em>}
          </span>
        )}
        {/* 大型目标指定的那一格：距离和视线按它算。 */}
        {r.targetCell && bigTarget && (
          <span className="roll-measure">
            瞄准第 {r.targetCell.y + 1} 行第 {r.targetCell.x + 1} 列
          </span>
        )}
      </header>
      {/* 自动攻击里专注、虚弱、隐匿由服务器结算（C 包），不再提醒手动加骰、弃置；手动掷骰照旧提醒。 */}
      {r.kind === "attack" && !r.automatic && <RollHints roll={r} view={p.view} pkg={p.pkg} units={units} seated={p.seated} run={p.run} />}
      {pools.map((pool) => {
        const list = r.dice.map((d, i) => [d, i] as const).filter(([d]) => d.pool === pool);
        // 固定检定不掷骰，没有骰子这一排。
        if (pool === "test" && !list.length && r.test?.automaticSuccesses !== undefined) return null;
        // 检定骰没有能加的，不给＋。
        const addable = locked ? [] : p.pkg.dice.filter((d) => pool === "free" || d.pool === pool);
        return (
          <div key={pool} className={`roll-pool ${pool}`}>
            {(pool === "attack" || pool === "defense") && <span className="pool-name">{pool === "attack" ? "攻击骰" : "防御骰"}</span>}
            {list.map(([d, i]) => (
              <Die
                key={i}
                die={d}
                def={dice.get(d.dieId)}
                landAt={anim?.land.get(i)}
                token={anim?.token}
                disabled={locked}
                onReroll={() => op({ type: "roll.reroll", dieIndex: i })}
                onRemove={() => op({ type: "roll.removeDie", dieIndex: i })}
              />
            ))}
            {(pool === "attack" || pool === "defense") && !list.length && <span className="pool-empty">无</span>}
            {addable.length > 0 && (
              <button className="die-plus" aria-expanded={adding === pool} onClick={() => setAdding(adding === pool ? null : pool)} title="加一颗骰">
                +
              </button>
            )}
            {addable.length > 0 && adding === pool && (
              <AddMenu
                dice={addable}
                onPick={(id) => {
                  setAdding(null);
                  p.onAdd(pool);
                  op({ type: "roll.addDice", dice: [id], pool });
                }}
              />
            )}
          </div>
        );
      })}
      {t && (
        <Reveal after={settled} token={anim?.token} className="roll-result">
          {/* 两行和上面两排骰子对应：攻击方掷出的、防御方挡掉的。 */}
          <div className="tally">
            <Stat k="damage" n={Math.max(0, t.damage)} />
            <Stat k="surge" n={t.surge} note={t.evade > 0 || r.modifiers.surgeSpent > 0 ? `可用 ${t.netSurge}` : undefined} />
            {/* 近战本来不看精度；效果给近战加了门槛（#765）时也列出来。 */}
            {(ranged || r.requiredAccuracy != null) && (
              <Stat
                k="accuracy"
                n={t.accuracy}
                warn={t.hit === false && t.dodge === 0 && !r.missReason}
                note={accuracyNote(r, t.accuracy)}
              />
            )}
          </div>
          <div className="tally">
            {/* 减值超过掷出的数时按 0 算，和服务器结算一致；减了多少在结算明细里。 */}
            <Stat k="block" n={Math.max(0, t.block)} note={r.modifiers.pierce > 0 ? `穿透后 ${Math.max(0, t.block - r.modifiers.pierce)}` : undefined} />
            {t.evade > 0 && <Stat k="evade" n={t.evade} note="抵掉涌动" />}
            {t.dodge > 0 && <Stat k="dodge" />}
          </div>
          {!settling(r) && (
            <div className={t.hit === false ? "verdict miss" : "verdict"}>
              {verdictText(r)}
              {fall && <b className="verdict-fall">{fall}</b>}
              {t.hit === null && <small>距离未知，自己确认够不够得到</small>}
            </div>
          )}
        </Reveal>
      )}
      {/* 花涌动和结算按钮带着结果（够不够花、伤害几点），也跟汇总一起落定后淡入。 */}
      {t && !locked && surges.length > 0 && (
        <Reveal after={settled} token={anim?.token} className="surge-buttons">
          <span className="surge-lead">花涌动：</span>
          {/* 掷骰记录里没写用的是哪件武器时，手上有两件就都列出来，按武器名分开。 */}
          {surges.map((set) => (
            <Fragment key={set.id}>
              {set.from && <span className="surge-lead">{set.from}</span>}
              {set.surges.map((s, i) => {
                // 有中文说明就按中文显示、记日志，原文放悬停提示；有说明时不再重复按数值拼的“+1 伤害”。
                const text = surgeText(s, p.pkg.conditions);
                return (
                  <button
                    key={i}
                    disabled={t.netSurge < s.cost}
                    title={s.textZh?.trim() && s.text ? s.text : undefined}
                    onClick={() =>
                      op({ type: "roll.modify", surgeSpent: s.cost, damage: s.damage ?? 0, pierce: s.pierce ?? 0, accuracy: s.accuracy ?? 0, note: text || undefined })
                    }
                  >
                    <span className="s-surge">
                      {sym.surge}
                      {s.cost}
                    </span>
                    {text}
                  </button>
                );
              })}
            </Fragment>
          ))}
        </Reveal>
      )}
      {r.test ? (
        <Reveal after={settled} token={anim?.token} className="roll-result">
          <TestResult test={r.test} settling={settling(r)} />
        </Reveal>
      ) : (
        !t && (
          <Reveal after={settled} token={anim?.token} className="roll-result">
            <FreeTotal roll={r} dice={dice} />
          </Reveal>
        )
      )}
      {r.modifiers.notes.length > 0 && <p className="roll-notes muted">{r.modifiers.notes.join(" · ")}</p>}
      {!locked && (
        <div className="roll-actions">
          <button className={adjusting ? "on" : ""} onClick={() => setAdjusting((v) => !v)}>
            手动修正
          </button>
          <span className="spacer" />
          {/* 未命中不能结算，结论里已经写了；修正到命中后按钮再出来。 */}
          {r.kind === "attack" && t?.hit !== false && (
            <Reveal after={settled} token={anim?.token} className="apply-slot">
              <button className="primary" onClick={() => op({ type: "attack.apply" })}>
                结算 {t?.netDamage ?? 0} 点伤害
              </button>
            </Reveal>
          )}
        </div>
      )}
      {/* 手动攻击点了结算以后按钮就没了，留一句告诉玩家记上了；自动攻击的结论已经写了实际伤害，不再重复。 */}
      {r.applied && r.kind === "attack" && !r.automatic && <div className="applied">已结算：伤害已记到目标身上</div>}
      {/* 自动攻击的结算明细（#259），默认收着：没结算完是按当前骰面的估算，结算完是实际结果。 */}
      {r.attackDetails && r.attackDetails.length > 0 && (
        <details className="roll-details">
          <summary>{r.applied ? "结算明细" : "估算明细"}</summary>
          <ol>
            {r.attackDetails.map((d, i) => (
              <li key={i}>{d}</li>
            ))}
          </ol>
        </details>
      )}
      {adjusting && !locked && (
        <div className="modifiers">
          {/* 闪避成功（#324）能增能减；旧存档的修正里没有这项，按 0 算。 */}
          {(r.kind === "attack" ? (["damage", "surge", "accuracy", "pierce", "block", "evade", "dodge"] as const) : (["damage", "surge", "accuracy", "block", "evade", "dodge"] as const)).map((k) => {
            const n = r.modifiers[k] ?? 0;
            return (
              <span key={k} className={k === "dodge" ? "mod wide" : "mod"}>
                <small>{modName[k]}</small>
                <button onClick={() => op({ type: "roll.modify", [k]: -1 })}>−</button>
                <b>{n > 0 ? `+${n}` : n}</b>
                <button onClick={() => op({ type: "roll.modify", [k]: 1 })}>+</button>
              </span>
            );
          })}
        </div>
      )}
    </div>
  );
}

/**
 * 攻防双方身上要顾及的状态：掷骰时提醒骰池和结果的修正（专注加骰、虚弱和隐匿的增减），
 * 结算后提醒攻击方弃置用掉的状态，坐下的人能一键弃置。只提醒，平台不改骰子和数值。
 */
function RollHints(p: { roll: Roll; view: TableView; pkg: ContentPackage; units: Map<string, UnitDef>; seated: boolean; run: Props["run"] }) {
  const { roll: r, view, pkg, units } = p;
  const attacker = view.figures.find((f) => f.id === r.attackerFigureId);
  const target = r.targetFigureId ? view.figures.find((f) => f.id === r.targetFigureId) : undefined;
  const lines = r.applied
    ? hintsFor(attacker, "afterAttack", pkg).map((h) => ({ h, f: attacker!, discard: true }))
    : [...hintsFor(attacker, "attack", pkg).map((h) => ({ h, f: attacker!, discard: false })), ...hintsFor(target, "defend", pkg).map((h) => ({ h, f: target!, discard: false }))];
  if (!lines.length) return null;
  return (
    <ul className="roll-hints">
      {lines.map(({ h, f, discard }) => (
        <li key={`${f.id}:${h.condition.id}`}>
          <i className="cond-dot" style={{ background: h.condition.color }} />
          <b>{zhName(h.condition)}</b>（{figureName(f, units)}）：{h.text}
          {discard && p.seated && (
            <button onClick={() => void p.run({ type: "figure.adjust", figureId: f.id, conditionsRemove: [h.condition.id] })}>弃置</button>
          )}
        </li>
      ))}
    </ul>
  );
}

/**
 * 属性检定的结论：骰面上每个涌动符号算 1 个成功，加上同一目标上次没过时留下的，够数就通过。
 * 没过时服务器把这次的成功留给下次对同一目标的同一项检定。
 */
function TestResult({ test: t, settling }: { test: RollTest; settling: boolean }) {
  // 这次的有效成功 = 掷出的 + 固定的 - 扣分，最低到零；再加上次留下的和效果修正（#378，契约第 8 节，服务器同样这么算）。
  // 新记录分开给这两项；旧记录没有，只能把总数里多出来的都当成上次留下的。总数一律用保存的 total。
  const penalty = t.penalty ?? 0;
  const fixed = t.automaticSuccesses;
  const own = t.rolled + (fixed ?? 0);
  const split = t.priorRetained !== undefined || t.successModifier !== undefined;
  const carried = split ? (t.priorRetained ?? 0) : t.total - Math.max(0, own - penalty);
  const modifier = split ? (t.successModifier ?? 0) : 0;
  const notes = [
    penalty > 0 && `扣 ${penalty}`,
    carried > 0 && `加上次留下的 ${carried}`,
    modifier > 0 && `效果加 ${modifier}`,
    modifier < 0 && `效果减 ${-modifier}`,
  ].filter(Boolean);
  const why = [
    fixed !== undefined && "没有这项属性的骰子，不掷骰，按固定成功数算",
    // 扣分有两个来源：剧本规则（附近有指定棋子），或对方在掷骰前花威胁减成功（服务器都并进 penalty）。
    penalty > 0 && "剧本规则或对方花威胁，扣掉了这次的一些成功",
  ].filter(Boolean);
  return (
    <>
      <div className="tally">
        <span className="stat s-surge" title={why.join("；") || undefined}>
          {/* 固定检定（#213）：固定 0 个也照样写出来。 */}
          {sym.surge}
          {fixed !== undefined && t.rolled === 0 ? "固定成功" : "成功"}
          <b>{own}</b>
          {notes.length > 0 && <small>（{notes.join("，")}，共 {t.total}）</small>}
        </span>
        <span className="stat">
          需要<b>{t.required}</b>
        </span>
      </div>
      {!settling && (
        <div className={t.passed ? "verdict pass" : "verdict miss"}>{t.passed ? "检定通过" : t.retained > 0 ? `没过，${t.retained} 个成功留到下次` : "没过"}</div>
      )}
    </>
  );
}

/** 自由掷骰服务器不算汇总，这里把各符号加起来方便看。 */
function FreeTotal({ roll, dice }: { roll: Roll; dice: Map<string, DieDef> }) {
  const keys = ["damage", "surge", "accuracy", "block", "evade", "dodge"] as const;
  const sum = Object.fromEntries(keys.map((k) => [k, 0])) as Record<(typeof keys)[number], number>;
  for (const d of roll.dice) {
    // 结果被移除的骰子（#1006）只留骰面给人看，不计数。
    if (d.resultRemoved) continue;
    const f = dice.get(d.dieId)?.faces[d.face];
    if (f) keys.forEach((k) => (sum[k] += f[k] ?? 0));
  }
  const m = roll.modifiers;
  sum.damage += m.damage;
  sum.surge += m.surge;
  sum.accuracy += m.accuracy;
  sum.block += m.block;
  sum.evade += m.evade;
  sum.dodge += m.dodge ?? 0;
  // 闪避成功只表示“有”，减到 0 以下也不显示。
  const shown = keys.filter((k) => (k === "dodge" ? sum[k] > 0 : sum[k]));
  if (!shown.length) return null;
  return <div className="tally">{shown.map((k) => (k === "dodge" ? <Stat key={k} k={k} /> : <Stat key={k} k={k} n={sum[k]} />))}</div>;
}

const modName = { damage: "伤害", surge: "涌动", accuracy: "精度", pierce: "穿透", block: "格挡", evade: "闪避", dodge: "闪避成功" };
