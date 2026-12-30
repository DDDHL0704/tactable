// 选下一关（整屏）：走过的路在上面一行，从“现在”分岔，接到下面几张任务牌上。
// 点牌只是看，那条路亮起来；出发、定下、跳过都在底座的键上。谁能选、能跳过看 nextStep，和星图同一份。

import { Fragment, memo, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore, type CSSProperties, type ReactNode, type RefObject } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, ContentPackage, MapDef } from "../api/types";
import { origName, zhName } from "../table/labels";
import { MapCover } from "../table/MapThumb";
import { useDismiss } from "../ui/dismiss";
import { roomEntry } from "./activeChoices";
import { CardArt } from "./CardRack";
import { missionCard, type MissionCard } from "./MissionFace";
import { DROPPED, nextStep } from "./nextStep";
import { PageKey, PageShell } from "./PageShell";
import { cardIndex, heroName, type editLoadout } from "./Preparation";
import { reserving, sideName, type CampaignHero, type CampaignStory, type OwnedCard, type Storybook } from "./story";
import { Emblem, useArm } from "./StoryParts";
import "./bridge-prep.css";
import "./bridge-pick.css";

/** 一个去处。whose 是谁带来的：某个英雄的个人支线，或指挥官方的议程；stakes 是选它对另一方有什么影响，只写牌上印着、已经公开的；ready 是内容包里有这一关，开得了房。 */
export type Goal = { id: string; name: string; orig?: string; card: MissionCard | null; map?: MapDef; whose?: { label: string; image?: string | null; foe?: boolean }; stakes: string[]; ready: boolean };

/** 牌多到两排摆不下，改成一条条的短名单。 */
const LONG = 8;
/** 线在牌顶上面多高的地方横过去：两排牌之间的缝也够它走。 */
const DROP = 11;

/** 牌面上标题那几行以外的正文，就是任务的由头。 */
const tale = (def: CardDef) => (def.textZh ?? "").trim().split(/\n\s*\n/).slice(1).join("\n").split(/\n+/).filter((l) => l.trim());

/** 从“现在”往下，在牌顶上面横过去，再落到那张牌的正上方；拐角切一刀，像电路板上的线。 */
export function wire(from: { x: number; y: number }, to: { x: number; y: number }): string {
  const [x0, y0, x1, y1] = [from.x, from.y, to.x, to.y].map(Math.round);
  const across = x1 - x0;
  if (Math.abs(across) < 4) return `M${x0} ${y0}V${y1}`;
  const lane = y1 - DROP;
  const cut = Math.min(8, Math.abs(across) / 2);
  const s = Math.sign(across);
  return `M${x0} ${y0}V${lane - cut}L${x0 + s * cut} ${lane}H${x1 - s * cut}L${x1} ${lane + cut}V${y1}`;
}

/** 走过的几站从最近的往前数，free 这么宽摆得下几站；摆不下的收成“前 N 关”，它自己也占一格。stop 是名字以外的圆点和连线。 */
export function fitTrail(names: string[], free: number, px: number, stop: number): number {
  const wide = (s: string) => stop + [...s].reduce((n, c) => n + (c > "\u00ff" ? px : px * 0.6), 0);
  let left = free;
  for (let i = names.length - 1; i >= 0; i--) {
    left -= wide(names[i]);
    if (left < (i ? wide(`前 ${i} 关`) : 0)) return names.length - 1 - i;
  }
  return names.length;
}

/** 选中一关以后主键写什么。by 是这一关归别人出发时那一方的名字。 */
export function goKey(sel: Pick<Goal, "name" | "ready">, at: { solo: boolean; reserve: boolean; by: string | null; over: string[] }): { label: string; note?: string; off?: boolean } {
  if (at.reserve) return { label: `就定「${sel.name}」` };
  if (!sel.ready) return { label: `去不了「${sel.name}」`, note: "内容包里没有这一关的地图", off: true };
  const label = at.solo ? "出发" : `出发去「${sel.name}」`;
  if (at.by) return { label, note: `由${at.by}出发`, off: true };
  return at.over.length ? { label, note: "先把带多的物品放下", off: true } : { label };
}

/** 服务器的提示里，“请选择……”“或跳过”顶上那句和底座的键已经说了，只留别的，比如选定后不能更改。 */
export const promptRest = (prompt: string) => prompt.split(/[，。]/).filter((s) => s && !/^(请选择|或跳过)/.test(s)).join("，");

/** 谁带多了：超过上限的方案开不了任务，在出发键上先说。和关前整理那一栏同一个算法。 */
export function overloaded(edit: ReturnType<typeof editLoadout>, heroes: CampaignHero[]): string[] {
  const { items, holder, carried, loadout } = edit;
  return heroes
    .filter((h) => {
      const mine = items.filter((i) => holder(i) === h.id && carried(i.ownedCardId));
      const groups = mine.flatMap((i) => i.itemLimitGroup ?? []);
      return Object.entries(loadout.limits).some(([c, max]) => mine.filter((i) => i.itemCategory === c).length > max) || new Set(groups).size < groups.length;
    })
    .map(heroName);
}

const phone = "(max-width: 600px)";
const onPhone = (changed: () => void) => {
  const m = window.matchMedia(phone);
  m.addEventListener("change", changed);
  return () => m.removeEventListener("change", changed);
};
/** 手机上没有右边那块屏幕，选中的那关摊在它那一排牌下面。 */
const usePhone = () => useSyncExternalStore(onPhone, () => window.matchMedia(phone).matches, () => false);

/** 量出“现在”和每张牌的位置，画出一条条线；牌挪了、变大了就重画。 */
function useWires(room: RefObject<HTMLDivElement | null>, watch: string) {
  const [wires, setWires] = useState<{ id: string; d: string }[]>([]);
  useLayoutEffect(() => {
    const el = room.current!;
    const goals = [...el.querySelectorAll<HTMLElement>("[data-goal]")];
    const draw = () => {
      const base = el.getBoundingClientRect();
      const dot = el.querySelector(".pick-route .here i")?.getBoundingClientRect();
      if (!dot) return;
      const from = { x: dot.left + dot.width / 2 - base.left, y: dot.bottom - base.top };
      const next = goals.map((g) => {
        const b = g.getBoundingClientRect();
        return { id: g.dataset.goal!, d: wire(from, { x: b.left + b.width / 2 - base.left, y: b.top - base.top }) };
      });
      setWires((old) => (JSON.stringify(old) === JSON.stringify(next) ? old : next));
    };
    const ro = new ResizeObserver(draw);
    for (const x of [el, ...goals, ...el.querySelectorAll(".pick-cards, .pick-route li")]) ro.observe(x);
    draw();
    return () => ro.disconnect();
  }, [room, watch]);
  return wires;
}

/** 上面那一行摆得下几站。右边大屏要占的地方先留出来，点开牌时这一行不变。 */
function useTrail(room: RefObject<HTMLDivElement | null>, played: string[], rest: string[], beside: boolean) {
  const [n, setN] = useState(4);
  const names = played.join("\n");
  const tail = rest.join("\n");
  useLayoutEffect(() => {
    const el = room.current!;
    const fit = () => {
      const css = getComputedStyle(el);
      const size = (name: string) => parseFloat(css.getPropertyValue(name)) || 0;
      const px = parseFloat(getComputedStyle(el.querySelector(".pick-route")!).fontSize);
      const stop = size("--stop");
      const taken = tail.split("\n").reduce((sum, s) => sum + stop + s.length * px, 0);
      const free = el.clientWidth - size("padding-left") - size("padding-right") - (beside ? size("--big-w") + size("--gap") : 0) - taken;
      setN(fitTrail(names ? names.split("\n") : [], free, px, stop));
    };
    const ro = new ResizeObserver(fit);
    ro.observe(el);
    fit();
    return () => ro.disconnect();
  }, [room, names, tail, beside]);
  return n;
}

/** 牌上的画：原牌上面三成是画，下面是外文，只截画；议程牌的画上沿还压着一条外文，截得更靠里。开场和强制任务没有牌，用这一关的地图；再没有就写头一个字。 */
const Scene = ({ goal }: { goal: Goal }) => (
  <span className={goal.card?.def.preparation?.missionId ? "pick-scene plot" : "pick-scene"}>
    {goal.card?.def.image ? <CardArt card={goal.card.def} /> : goal.map ? <MapCover map={goal.map} w={10} h={4} /> : <i aria-hidden>{goal.name.slice(0, 1)}</i>}
  </span>
);

/** 一张任务牌：画、名字、地点、谁的支线、奖励，每张摆在同一个位置，好横着比。讲什么故事点开才写。 */
const GoalCard = memo(function GoalCard({ goal, on, off, onPick }: { goal: Goal; on: boolean; off: boolean; onPick: (id: string) => void }) {
  const { card, whose } = goal;
  return (
    <li className={[on && "on", off && "off"].filter(Boolean).join(" ") || undefined} data-goal={goal.id}>
      <button type="button" className="pick-card" aria-pressed={on} title={goal.orig} onClick={() => onPick(goal.id)}>
        <Scene goal={goal} />
        <strong>{goal.name}</strong>
        {card?.place && <span className="pick-place">{card.place}</span>}
        {whose && (
          <span className={whose.foe ? "pick-hero foe" : "pick-hero"}>
            {whose.image && <img src={assetUrl(whose.image)} alt="" loading="lazy" draggable={false} />}
            {whose.label}
          </span>
        )}
        {card?.prize && <span className="pick-prize">奖励：{card.prize}</span>}
      </button>
    </li>
  );
});

/** 这一关讲什么、奖励的牌写了什么、对另一方有什么影响。kind：only 只有一关，摆原牌；side 在右边大屏；under 在手机上摊在牌下面。brief 是旁边那张牌上已经写了地点和奖励，不再写一遍。 */
function Sheet({ goal, kind, brief, onZoom }: { goal: Goal; kind: "only" | "side" | "under"; brief: boolean; onZoom: (card: CardDef) => void }) {
  const { card } = goal;
  const face = kind !== "under";
  const where = [card?.place, goal.whose?.label].filter(Boolean).join("，");
  return (
    <article className={kind === "only" ? "pick-sheet solo" : face ? "pick-sheet" : "pick-more"} data-goal={kind === "only" ? goal.id : undefined}>
      {face && card?.def.image ? (
        <button type="button" className={card.def.preparation?.missionId ? "pick-face agenda" : "pick-face"} aria-label="看原牌" onClick={() => onZoom(card.def)}>
          {kind === "only" ? <CardArt card={card.def} /> : <Scene goal={goal} />}
        </button>
      ) : (
        kind === "only" && <Scene goal={goal} />
      )}
      <div className="pick-read">
        {face && <h3 title={goal.orig}>{goal.name}</h3>}
        {!brief && where && <p className="pick-where">{where}</p>}
        {card && tale(card.def).map((l, i) => <p key={i}>{l}</p>)}
        {!brief && card?.prize && <p className="pick-prize">奖励：{card.prize}</p>}
        {card?.rewards.map((r) => (
          <button key={r.id} type="button" className="pick-reward" onClick={() => onZoom(r)}>
            <CardArt card={r} />
            <span>
              {(card.rewards.length > 1 || brief) && <b>{zhName(r)}</b>}
              {r.textZh?.trim() || r.text?.trim() || zhName(r)}
            </span>
          </button>
        ))}
        {goal.stakes.map((s) => (
          <p key={s} className="pick-stake">
            {s}
          </p>
        ))}
      </div>
    </article>
  );
}

/** 盖住整屏的一层：点空处或按 Esc 收起。 */
function Cover({ className, onClose, children }: { className: string; onClose: () => void; children: ReactNode }) {
  const ref = useDismiss<HTMLDivElement>(true, onClose);
  return (
    <div ref={ref} className={`rack-zoom ${className}`} onClick={(e) => e.target === e.currentTarget && onClose()}>
      {children}
    </div>
  );
}

type Props = {
  book: Storybook;
  progress: CampaignStory;
  pkg: ContentPackage | null;
  owned: OwnedCard[];
  activeRoomId?: string | null;
  /** 任务房间在等本人选择，进房键上写出来。 */
  choosing?: boolean;
  busy: boolean;
  error?: string | null;
  hold?: string | true | null;
  /** 支线牌堆：还剩几张，点开看翻开的牌。没有牌堆的书可以登记翻开的几张。 */
  pile?: { left: number; view: ReactNode } | null;
  /** 英雄方关前能整理物品：谁带多了。 */
  gear?: { over: string[] } | null;
  /** 整备做到一半买了强制任务：指挥官方开房前还能退回这张议程。 */
  paused?: boolean;
  /** 右上角的小键（静音）。 */
  tools?: ReactNode;
  onStart: (missionId: string) => void;
  /** 当场定下一关：交服务器给的选项。 */
  onChoose: (optionId: string) => void;
  onAbandon: () => void;
  onChoices: (missionIds: string[]) => void;
  onSkip: (stepId: string) => void;
  onUndo: () => void;
  /** 去看整张战役页；整理物品也在那里。 */
  onAside: () => void;
};

/** 换一步（对方开了房、候选变了）时由外面换 key 整个重来：选中的、点开的大图都不留。 */
export function MissionPick(props: Props) {
  const { book, progress, pkg, owned, activeRoomId, choosing, busy, error, hold, pile, gear, paused, tools } = props;
  const { you } = progress;
  const { armed, press } = useArm();
  // 放弃的后果有一行字要读，等久一点。
  const leave = useArm(undefined, 6000);
  const step = nextStep(book, progress, { activeRoomId, hold, sideDeck: Boolean(pile) });
  // 当场定下一关：只认本席收到的选项，任务以外的（跳过）照样给键。
  const options = !activeRoomId && reserving(progress) ? (progress.choice?.options ?? []) : [];
  const reserve = options.filter((o) => o.id.startsWith("mission:"));
  const ids = activeRoomId ? (progress.active ? [progress.active] : []) : reserve.length ? reserve.map((o) => o.id.slice(8)) : step.candidates;
  const key = ids.join();
  const goals = useMemo(describe, [book, pkg, owned, progress, key]);
  const [pick, setPick] = useState<string | null>(null);
  // 登记翻开的支线：null 是没在登记，否则是勾上的任务。
  const [marks, setMarks] = useState<ReadonlySet<string> | null>(null);
  const [zoom, setZoom] = useState<CardDef | null>(null);
  const [piling, setPiling] = useState(false);
  const [past, setPast] = useState(false);
  const [going, setGoing] = useState(false);
  const solo = goals.length === 1;
  const sel = solo ? goals[0] : (goals.find((g) => g.id === pick) ?? null);
  const narrow = usePhone();
  const room = useRef<HTMLDivElement>(null);
  // 手机上摊开的那段要是在底座下面，滚上来。
  useLayoutEffect(() => {
    if (narrow && pick) room.current?.querySelector(".pick-under")?.scrollIntoView({ block: "nearest" });
  }, [narrow, pick]);

  const mine = reserve.length > 0 || goals.some((g) => step.opens(g.id));
  const over = gear?.over ?? [];
  const later = progress.reservedMissionId && progress.reservedMissionId !== progress.active && !progress.next.includes(progress.reservedMissionId) ? progress.reservedMissionId : null;
  const kept = useTrail(room, progress.played.map((p) => titleOf(p.missionId)), ["现在", ...(later ? [titleOf(later)] : [])], !solo && !narrow);
  const folded = Math.max(0, progress.played.length - kept);
  const wires = useWires(room, `${key}|${sel?.id}|${narrow}|${folded}`);
  const long = goals.length > LONG;
  const cols = goals.length <= 4 ? goals.length : Math.ceil(goals.length / 2);
  const onPick = useMemo(
    () => (marks ? (id: string) => setMarks((m) => new Set(m!.has(id) ? [...m!].filter((x) => x !== id) : [...m!, id])) : setPick),
    [marks !== null],
  );
  const line = said();
  // 名单太长时线会从一条条之间漏出来，不画。
  const lit = !long && !marks && sel && wires.find((w) => w.id === sel.id);
  const keys = small();
  const main = big();

  return (
    <PageShell
      name="pick"
      seat={you}
      call={line.call}
      act={line.act}
      wait={line.wait}
      left={
        <button type="button" onClick={props.onAside}>
          战役
        </button>
      }
      right={tools}
      error={error}
      dock={
        (main || keys.length > 0) && (
          <>
            {keys}
            {main}
          </>
        )
      }
    >
      <div className={["pick-room", solo ? "solo" : sel && !narrow && !marks && "open"].filter(Boolean).join(" ")} ref={room} style={{ "--cols": cols, "--rows": goals.length > 4 ? 2 : 1 } as CSSProperties}>
        <svg className="pick-wires" aria-hidden>
          {!long && wires.map((w) => <path key={w.id} d={w.d} />)}
          {lit && <path key={`lit-${sel.id}`} className="lit" pathLength={1} d={lit.d} />}
          {lit && going && busy && <path className="run" pathLength={1} d={lit.d} />}
        </svg>
        <ol className="pick-route">
          {folded > 0 && (
            <li className="before">
              <button type="button" onClick={() => setPast(true)}>
                {`前 ${folded} 关`}
              </button>
            </li>
          )}
          {progress.played.slice(folded).map((p, i) => stop(p, i))}
          <li className="here">
            <i />
            <span>现在</span>
          </li>
          {later && (
            <li className="later">
              <i />
              <span>{titleOf(later)}</span>
            </li>
          )}
        </ol>
        {!solo && goals.length > 0 && (
          <ul className={long ? "pick-cards long" : "pick-cards"}>
            {goals.map((g, i) => {
              const fixed = marks !== null && step.agendas.has(g.id);
              const on = marks ? marks.has(g.id) : g === sel;
              return (
                <Fragment key={g.id}>
                  <GoalCard goal={g} on={on} off={marks !== null && !on} onPick={fixed ? ignore : onPick} />
                  {narrow && on && !marks && (g.card || g.stakes.length > 0) && (
                    <li className={!long && i % 2 ? "pick-under right" : "pick-under"}>
                      <Sheet goal={g} kind="under" brief={!long} onZoom={setZoom} />
                    </li>
                  )}
                </Fragment>
              );
            })}
          </ul>
        )}
        {sel && !marks && (solo || !narrow) && <Sheet key={sel.id} goal={sel} kind={solo ? "only" : "side"} brief={!solo && !long} onZoom={setZoom} />}
      </div>
      {zoom && (
        <Cover className="pick-zoom" onClose={() => setZoom(null)}>
          <CardArt card={zoom} />
          {zoom.textZh?.trim() && (
            <div>
              <h3>{zhName(zoom)}</h3>
              <p>{zoom.textZh.trim()}</p>
            </div>
          )}
        </Cover>
      )}
      {piling && pile && (
        <Cover className="pick-pile" onClose={() => setPiling(false)}>
          {pile.view}
        </Cover>
      )}
      {past && (
        <Cover className="pick-pile" onClose={() => setPast(false)}>
          <ol className="pick-past" style={{ "--rows": progress.played.length > LONG ? Math.ceil(progress.played.length / 2) : progress.played.length } as CSSProperties}>
            {progress.played.map((p, i) => stop(p, i, true))}
          </ol>
        </Cover>
      )}
    </PageShell>
  );

  /** 走过的一站：胜方的徽记和名字；展开的单子里再写谁赢的。 */
  function stop(p: CampaignStory["played"][number], at: number, full?: boolean) {
    const end = p.status === "abandoned" ? "放弃" : p.winner ? `${sideName(book, p.winner)}胜` : undefined;
    return (
      <li key={at} className={p.status === "abandoned" ? "left" : p.winner ? `won ${p.winner}` : undefined} title={full ? undefined : end}>
        <i>{p.status === "settled" && p.winner && <Emblem book={book} seat={p.winner} className="pick-emblem" />}</i>
        <span>{titleOf(p.missionId)}</span>
        {full && <em>{end}</em>}
      </li>
    );
  }

  function titleOf(id: string) {
    const s = pkg?.scenarios.find((x) => x.id === book.missions.find((m) => m.id === id)?.scenarioId);
    return s ? zhName(s) : id;
  }

  /** 每个去处的牌面和影响，按书和包算一次，点牌不重算。议程只从双方都看得到的牌里找。 */
  function describe(): Goal[] {
    const cards = cardIndex(pkg?.cards);
    const units = pkg?.units ?? [];
    const plots = owned.flatMap((o) => (o.visibility === "all" ? (cards.get(o.cardDefId) ?? []) : []));
    // 房一开，服务器就不再把这关列进议程支线；桌上摆着的那张议程还在，照它认。
    const laid = new Set(plots.flatMap((c) => c.preparation?.missionId ?? []));
    const agenda = (id: string) => step.agendas.has(id) || laid.has(id);
    const faceOf = (id: string) => missionCard(book, id, agenda(id) || step.kind(id) === "forced", cards, units, plots);
    const foe = sideName(book, "p1");
    // 议程支线摆着没打，英雄方打完别的支线，指挥官方就拿走这张议程的奖励。
    const lost = (id: string) => (step.kind(id) === "side" ? [...step.agendas].flatMap((a) => (a === id ? [] : (faceOf(a)?.elsewhere ?? []))).join("") : "");
    return ids.map((id) => {
      const card = faceOf(id);
      const scenario = pkg?.scenarios.find((s) => s.id === book.missions.find((m) => m.id === id)?.scenarioId);
      const heroDef = book.preparation?.sideDeck?.personal.find((c) => c.missionId === id)?.heroUnitDefId;
      const gain = lost(id);
      return {
        id,
        name: scenario ? zhName(scenario) : (reserve.find((o) => o.id === `mission:${id}`)?.label ?? id),
        orig: scenario && origName(scenario),
        card,
        map: pkg?.maps.find((m) => m.id === scenario?.mapId),
        whose: card?.hero
          ? { label: `${card.hero}的个人支线`, image: units.find((u) => u.id === heroDef)?.image }
          : agenda(id) && step.kind(id) !== "forced"
            ? { label: `${foe}的议程支线`, image: book.sides.p1.emblem, foe: true }
            : undefined,
        stakes: [
          ...(card?.held ? [`打完这关，${foe}交回${card.held}`] : []),
          ...(card?.elsewhere && !activeRoomId ? [`先打别的支线，${foe}就得到${card.elsewhere}`] : []),
          ...(gain ? [`打这关，${foe}就得到${gain}`] : []),
        ],
        ready: Boolean(scenario),
      };
    });
  }

  /** 最上面那句：轮到谁、做什么。 */
  function said(): { call: string; act?: string | null; wait?: boolean } {
    if (activeRoomId) return { call: solo ? `正在打「${sel!.name}」` : "任务进行中", act: leave.armed && DROPPED };
    if (reserve.length) return { call: "现在定下一关", act: promptRest(progress.choice?.prompt ?? "") };
    if (typeof hold === "string") return { call: hold, wait: true };
    if (marks) return { call: "登记翻开的支线", act: "只点桌上翻开的那几张" };
    const other = step.chooser && step.chooser !== you ? sideName(book, step.chooser) : null;
    if (!goals.length) return step.registered ? { call: "登记的支线都不能打了" } : other ? { call: `等${other}选择`, wait: true } : { call: "没有能打的可选任务" };
    if (solo && step.kind(sel!.id) === "forced") {
      const rest = (progress.forcedQueue?.length ?? 1) - 1;
      return { call: `必须先打「${sel!.name}」`, act: [rest > 0 && `之后还有\u00a0${rest}\u00a0个强制任务`, paused && "打完接着整备"].filter(Boolean).join("，") };
    }
    if (other) return { call: `等${other}选下一关`, wait: true };
    if (solo) return { call: "可以出发了" };
    return { call: "轮到你选下一关" };
  }

  /** 底座左边的小键：不是每次都有，都不是这一步该按的。 */
  function small(): ReactNode[] {
    const list: ReactNode[] = [];
    const add = (id: string, label: string, act: () => void, more: { note?: string; go?: boolean; idle?: boolean; className?: string } = {}) =>
      list.push(
        <PageKey key={id} className={more.className} note={more.note} go={more.go} disabled={!more.idle && busy} onClick={act}>
          {label}
        </PageKey>,
      );
    if (marks) {
      add("cancel", "取消", () => setMarks(null));
      return list;
    }
    if (activeRoomId) add("abandon", leave.armed ? "再点一次放弃" : "放弃", () => leave.press("abandon", props.onAbandon), { className: leave.armed ? "pick-drop sure" : "pick-drop" });
    if (paused && you === "p1") add("undo", "撤销购买", props.onUndo);
    if (gear && !activeRoomId && !reserve.length) add("gear", "整理物品", props.onAside, { note: over.length ? `${over.join("、")}带多了` : undefined, go: over.length > 0, idle: true });
    if (pile) add("pile", "支线牌堆", () => setPiling(true), { note: `剩 ${pile.left} 张`, idle: true });
    // 没有电子牌堆的书，桌上翻开了哪几张要登记；和看牌堆同一个键，两样不会同时有。
    if (step.canRegister) add("mark", "支线牌堆", () => (setPick(null), setMarks(new Set())), { note: "登记翻开的", idle: true });
    if (step.canWiden && goals.length > 0) add("widen", "支线牌堆", () => props.onChoices([]), { note: "放宽回全部" });
    // 跳过收不回来，点两下。没有别的能按时它就是主键，见 big。
    if (goals.length > 0) {
      for (const o of options.filter((x) => !reserve.includes(x))) add(o.id, armed === o.id ? "再点一次" : o.label, () => press(o.id, () => props.onChoose(o.id)));
      if (step.skipId) add("skip", armed === step.skipId ? "再点一次" : "跳过", () => press(step.skipId!, () => props.onSkip(step.skipId!)));
    }
    return list;
  }

  /** 这一步该按的那个键。轮不到自己、也没有别的能按时没有。 */
  function big(): ReactNode {
    const main = (label: string, act: () => void, more: { note?: string | null; off?: boolean } = {}) => (
      <PageKey className="pick-go" go={!more.off} note={more.note} disabled={busy || more.off} onClick={act}>
        {label}
      </PageKey>
    );
    if (activeRoomId) return main(roomEntry(activeRoomId, progress.active, Boolean(choosing)), () => (location.hash = `#/room/${encodeURIComponent(activeRoomId)}`));
    if (marks) return main("只在这几张里选", () => (setMarks(null), props.onChoices([...marks])), { off: marks.size === 0, note: marks.size ? `翻开 ${marks.size} 张` : null });
    if (!goals.length) {
      if (step.canWiden) return main("放宽回全部", () => props.onChoices([]));
      return step.skipId && main(armed === step.skipId ? "再点一次确认跳过" : "跳过这一步", () => press(step.skipId!, () => props.onSkip(step.skipId!)));
    }
    if (!mine) return null;
    if (!sel) return main("先选一张任务牌", () => {}, { off: true });
    const depart = () => {
      setGoing(true);
      if (reserve.length) props.onChoose(`mission:${sel.id}`);
      else props.onStart(sel.id);
    };
    const opener = step.opener(sel.id);
    const { label, ...more } = goKey(sel, { solo, reserve: reserve.length > 0, by: step.opens(sel.id) || !opener ? null : sideName(book, opener), over });
    return main(label, depart, more);
  }
}

const ignore = () => {};
