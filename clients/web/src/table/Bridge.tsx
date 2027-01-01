// 指挥舱桌面上的摆设：底座上的屏幕和按键、两边的队伍、目标窗、工具和聊天入口。
// 只管样子。能不能点、点了发什么由 Table 算好传进来，和旧桌面用的是同一份。

import { useEffect, useRef, useState, type CSSProperties, type ReactNode, type Ref } from "react";
import type { ConnectionState } from "../api/hub";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Figure, Group, Seat, TableView, UnitDef } from "../api/types";
import { useDismiss } from "../ui/dismiss";
import { IconChevron } from "../ui/icons";
import { figureFace, maxHealth, maxStrain, nextFigures, noOwnActivation, perFigure, stateTags, tokensOf, usedOf } from "./activation";
import { conditionTip, figureNo, groupName, markerText, TERMS, zhName } from "./labels";
import { Word } from "./Words";
import { DiceRow } from "./UnitStats";
import { useRise } from "./GoalBoard";
import type { tallyOf } from "./goals";
import type { Headline } from "./headline";
import type { Burst } from "./bursts";
import { reducedMotion } from "./moments";
import type { Face } from "./weapons";
import { WhyButton } from "./WhyButton";

const ICONS = {
  move: "M4 18.5h12.5l3.5-2.4v-2.6l-6.4-1.9L11.4 3H5.8l.6 9.2ZM4 21h16",
  attack: "M12 2.5v5M12 16.5v5M2.5 12h5M16.5 12h5M12 5.5a6.5 6.5 0 0 1 0 13a6.5 6.5 0 0 1 0-13Z",
  interact: "M8 12V5.2a1.7 1.7 0 0 1 3.4 0V11m0-1V3.7a1.7 1.7 0 0 1 3.4 0V11m0-4.6a1.7 1.7 0 0 1 3.4 0v8.4c0 4-2.6 6.7-6.4 6.7-3.2 0-4.6-1.5-6-4L3.6 13.4c-.8-1.6 1.3-2.8 2.4-1.5L8 14.4",
  rest: "M12 20.5S3 15.2 3 8.9A4.9 4.9 0 0 1 12 6.2a4.9 4.9 0 0 1 9 2.7C21 15.2 12 20.5 12 20.5Z",
  goal: "M6 21V3.5h12.5l-3.2 4.7 3.2 4.7H6",
  end: "M5 12.5 10 17.5 19.5 6.5",
  next: "M4 8.5h14l-3.5-3.5M20 15.5H6l3.5 3.5",
  stay: "M8.5 5v14M15.5 5v14",
  cancel: "M6 6l12 12M18 6 6 18",
  chat: "M4 5h16v11H10l-4.5 4V16H4Z",
  tools: "M4 7h9M17 7h3M4 17h3M11 17h9M15 4.5v5M9 14.5v5",
};
export type KeyKind = "goal" | "move" | "attack" | "interact" | "rest" | "end" | "next" | "stay" | "cancel";

export const DeskIcon = ({ name }: { name: keyof typeof ICONS }) => (
  <svg className="desk-glyph" viewBox="0 0 24 24" aria-hidden>
    <path d={ICONS[name]} />
  </svg>
);

/** 底座上的大键。灰着的也点得动，点一下说原因；连原因都没有的就是按不动。 */
export function DeskKey({ ref, kind, label, note, on, reason, title, look = "", onClick }: { ref?: Ref<HTMLButtonElement>; kind: KeyKind; label: ReactNode; note?: ReactNode; on: boolean; reason?: string | null; title?: string; look?: string; onClick: () => void }) {
  return (
    <WhyButton ref={ref} className={`desk-key ${kind} ${look}`} on={on} reason={reason} title={title} onClick={onClick}>
      <DeskIcon name={kind} />
      <b>{label}</b>
      {note && <small>{note}</small>}
    </WhyButton>
  );
}

/** 一格一点的条，数得出还剩几点；点数多得排不下就画成连着的一条。whole：几枚并排，一枚就是一整段，数段数就是数人数。 */
export function DeskBar({ kind, now, max, whole }: { kind: "hp" | "strain"; now: number; max: number; whole?: boolean }) {
  const look = `desk-bar ${kind}${kind === "hp" && now * 3 <= max ? " low" : kind === "hp" && now * 2 <= max ? " mid" : ""}`;
  if (whole || max > 16)
    return (
      <span className={`${look} whole`}>
        <i style={{ width: `${(Math.min(now, max) / max) * 100}%` }} />
      </span>
    );
  return (
    <span className={look}>
      {Array.from({ length: max }, (_, i) => (
        <i key={i} className={i < now ? "on" : undefined} />
      ))}
    </span>
  );
}

/** 疲劳早就满了、多出来的掉了血：满着的那一行跟着地图上那一下亮一亮。 */
const Brim = ({ id, hits }: { id: string; hits?: Burst[] }) => hits?.filter((b) => b.id === id && b.fx === "spill").map((b) => <i key={b.key} className="desk-brim" style={{ animationDelay: `${b.delay}ms` }} />);

const hpOf = (f: Figure, face: Face | undefined) => {
  const max = maxHealth(f, face);
  return { max, now: Math.max(0, max - f.damage) };
};

function Art({ face, className }: { face: Face | undefined; className: string }) {
  return <span className={className}>{face?.image ? <img src={assetUrl(face.image)} alt="" draggable={false} /> : <b>{face ? zhName(face).slice(0, 1) : "?"}</b>}</span>;
}

/**
 * 底座左边：正在行动的人和他拿的武器，点一下看卡牌和能力；旁边是生命、疲劳和身上的状态。
 * using 是正在用的那把武器牌，排最前面；没有时两把一样亮，手机上只写有几把。没有疲劳的（部署单位）只有一根血条，和头像合成一块。
 */
export function DeskFigure({ figure: f, name, view, pkg, units, using, hits, onOpen }: { hits?: Burst[]; figure: Figure; name: string; view: TableView; pkg: ContentPackage; units: Map<string, UnitDef>; using?: string | null; onOpen: () => void }) {
  const face = figureFace(units.get(f.unitDefId), f, view, pkg);
  if (!face) return null;
  const hp = hpOf(f, face);
  const endurance = maxStrain(f, face);
  const held = face.weapons?.length ? face.weapons : [{ id: face.id, name: face.attack.type === "melee" ? "近战" : "远程", attack: face.attack }];
  const inUse = held.find((w) => w.id === using);
  const weapons = inUse ? [inUse, ...held.filter((w) => w !== inUse)] : held;
  const meter = (kind: "hp" | "strain", label: string, now: number, max: number) => (
    <div className="desk-meter">
      {kind === "strain" ? <Word tip={TERMS.疲劳}>{label}</Word> : <span>{label}</span>}
      <strong>
        {now}
        <small>/{max}</small>
      </strong>
      <DeskBar kind={kind} now={now} max={max} />
      {kind === "strain" && <Brim id={f.id} hits={hits} />}
    </div>
  );
  const meters = (
    <div className="desk-meters">
      {meter("hp", "生命", hp.now, hp.max)}
      {endurance !== null && meter("strain", "疲劳", f.strain, endurance)}
      <Ails figure={f} pkg={pkg} open />
    </div>
  );
  return (
    <div className={endurance === null ? "desk-figure solo" : "desk-figure"}>
      <button className={`desk-face ${f.owner}`} title="看卡牌和能力" onClick={onOpen}>
        <Art face={face} className="desk-art" />
        <span className={inUse || held.length < 2 ? "desk-name" : "desk-name many"}>
          <b>{name}</b>
          {weapons.slice(0, 2).map((w) => (
            <span key={w.id} className={inUse && w !== inUse ? "rest" : undefined}>
              {w.name}
              <DiceRow pkg={pkg} ids={w.attack.dice} />
            </span>
          ))}
          <span className="desk-arms">{held.length} 把武器</span>
        </span>
      </button>
      {meters}
    </div>
  );
}

/** 身上的状态：名字写全，悬停看说明；open 是点开也能看（队伍列表里整条都是按钮，点不开）。 */
function Ails({ figure: f, pkg, open }: { figure: Figure; pkg: ContentPackage; open?: boolean }) {
  const tags = stateTags(f, true);
  if (!f.conditions.length && !f.markers?.length && !tags.length) return null;
  return (
    <span className="desk-ails">
      {tags.map((t) =>
        open && t.title ? (
          <Word key={t.text} tip={t.title}>
            {t.text}
          </Word>
        ) : (
          <i key={t.text} title={t.title}>
            {t.text}
          </i>
        ),
      )}
      {f.conditions.map((id) => {
        const c = pkg.conditions.find((x) => x.id === id);
        if (!c) return null;
        const look = { ["--c" as string]: c.color };
        return open ? (
          <Word key={id} style={look} tip={conditionTip(c, true)}>
            {zhName(c)}
          </Word>
        ) : (
          <i key={id} style={look} title={conditionTip(c, true)}>
            {zhName(c)}
          </i>
        );
      })}
      {f.markers?.map((m) => (
        <i key={m.id}>{markerText(m)}</i>
      ))}
    </span>
  );
}

/** 行动小灯：前面写还剩几次，亮的是还能用的，追加的接在后面。自由桌面能点着改。 */
export function DeskPips({ total, left, onSet }: { total: number; left: number; onSet?: (n: number) => void }) {
  return (
    <span className="desk-pips" aria-label={`还能行动 ${left} 次`}>
      行动
      <b>{left}</b>
      {Array.from({ length: total }, (_, i) => {
        const on = i < left;
        return onSet ? <button key={i} className={on ? "on" : undefined} title={on ? "用掉一个行动" : "退回一个行动"} onClick={() => onSet(on ? left - 1 : left + 1)} /> : <i key={i} className={on ? "on" : undefined} />;
      })}
    </span>
  );
}

/** 已经付过、还没走的移动点：和“移动”键同一个图标，颜色跟图上能走的格子；走不动了就暗下去。 */
export const DeskSteps = ({ left, on }: { left: number; on: boolean }) => (
  <span className={on ? "desk-steps on" : "desk-steps"} role="img" aria-label={`还剩 ${left} 移动点`}>
    <DeskIcon name="move" />
    <b>{left}</b>
  </span>
);

/** 底座里挑人、挑组：一张脸一个键。 */
export function DeskPick({ face, name, note, on, onClick, onHover }: { face: Face | undefined; name: string; note?: ReactNode; on?: boolean; onClick: () => void; onHover?: (over: boolean) => void }) {
  return (
    <button className="desk-pick" aria-pressed={on} onClick={onClick} onMouseEnter={onHover && (() => onHover(true))} onMouseLeave={onHover && (() => onHover(false))} onFocus={onHover && (() => onHover(true))} onBlur={onHover && (() => onHover(false))}>
      <Art face={face} className="desk-art" />
      <b>{name}</b>
      {note}
    </button>
  );
}

/** 手机上队伍是横着划的一排：把第 at 个划到中间。已经整个看得见就不动；只划这一排，不带着页面滚。 */
function reveal(row: HTMLElement | null, at: number) {
  const mate = row?.children[at];
  if (!row || !mate || row.scrollWidth <= row.clientWidth || mate.matches(".boss")) return;
  const [box, here, pinned] = [row.getBoundingClientRect(), mate.getBoundingClientRect(), row.querySelector(".boss")?.clientWidth ?? 0];
  if (here.left >= box.left + pinned && here.right <= box.right) return;
  row.scrollTo({ left: row.scrollLeft + here.left - box.left - (box.width + pinned - here.width) / 2, behavior: reducedMotion() ? "auto" : "smooth" });
}

/**
 * 一方的队伍：头像、名字、逐枚血条，这一轮用没用过；英雄多写疲劳、速度和经验。
 * 点头像看卡牌、能力和装备。还没上场的收成一行，点开才列。
 */
export function Squad({ seat, view, pkg, units, selectedId, hits, onSelect, pickGroups, softPick, onPickGroup, xp, values, onCards }: {
  seat: Seat;
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  selectedId: string | null;
  /** 新的演法：地图上正冒着的字，头像跟着同一刻亮一下。 */
  hits?: Burst[];
  onSelect: (id: string) => void;
  /** 自己的待选里能选的部署组：点整条就选它。 */
  pickGroups?: Set<string>;
  /** 不催人选，只是现在点他就换他行动：淡一档。 */
  softPick?: boolean;
  onPickGroup?: (groupId: string) => void;
  xp?: Record<string, number>;
  /** 威胁、信用点这类跟着这一方走的数。 */
  values: ReactNode;
  /** 打开这一方的全部牌。 */
  onCards?: { label: string; open: () => void };
}) {
  const [all, setAll] = useState(false);
  const at = (id: string) => view.figures.find((f) => f.id === id);
  const groups = view.groups.filter((g) => g.owner === seat && !(g.figureIds.length && g.figureIds.every((id) => at(id)?.evacuated)));
  const here = (g: Group) => Boolean(g.heroId) || Boolean(pickGroups?.has(g.id)) || g.figureIds.some((id) => at(id)?.x != null && !at(id)!.defeated);
  const away = groups.filter((g) => !here(g));
  const act = view.activation;
  const waiting = perFigure(act) ? new Set(nextFigures(view).map((f) => f.id)) : null;
  const info = view.seats[seat];
  const shown = all ? groups : groups.filter(here);
  // 头目：没有英雄的那一方里的独特单位。手机上排不下时它在最前面，划的时候也不走。
  const boss = groups.some((g) => g.heroId) ? undefined : shown.find((g) => units.get(g.unitDefId)?.unique);
  // 被打的、点中的、正在行动的，换了就划过去看得见；同时换了几样，听最后一个。
  const row = useRef<HTMLUListElement>(null);
  const shot = view.rolls.filter((r) => r.kind === "attack").at(-1);
  const hit = shown.findIndex((g) => shot?.targetFigureId && g.figureIds.includes(shot.targetFigureId));
  const chosen = shown.findIndex((g) => selectedId && g.figureIds.includes(selectedId));
  const doing = shown.findIndex((g) => act?.actingGroupId === g.id);
  const acting = doing >= 0 ? doing : shown.findIndex((g) => act?.groupId === g.id);
  useEffect(() => reveal(row.current, hit), [shot?.id, hit]);
  useEffect(() => reveal(row.current, chosen), [chosen]);
  useEffect(() => reveal(row.current, acting), [acting]);
  return (
    <section className={`desk-squad ${seat} ${seat === (view.you ?? "p1") ? "near" : "far"}`} data-cover>
      <header>
        <span className="desk-values">
          {info.playerId && !info.connected && <span className="desk-away">不在线</span>}
          {values}
        </span>
        {onCards && (
          <button className="desk-cards" onClick={onCards.open}>
            {onCards.label}
          </button>
        )}
      </header>
      <ul ref={row} style={{ "--n": shown.length } as CSSProperties}>
        {shown.map((g) => {
          const unit = units.get(g.unitDefId);
          const figures = g.figureIds.flatMap((id) => at(id) ?? []).filter((f) => !f.evacuated);
          const first = figures.find((f) => !f.defeated) ?? figures[0];
          const face = figureFace(unit, first, view, pkg);
          const hero = view.mode === "campaign" && g.heroId ? first : undefined;
          const endurance = hero ? maxStrain(hero, face) : null;
          const now = act?.groupId === g.id || act?.actingGroupId === g.id;
          const spent = usedOf(g) >= tokensOf(g) && !noOwnActivation(g);
          const gone = figures.length > 0 && figures.every((f) => f.defeated || f.flags.withdrawn);
          const pick = pickGroups?.has(g.id) ? onPickGroup : undefined;
          const name = groupName(g, unit);
          return (
            <li key={g.id} className={["desk-mate", hero && "hero", g === boss && "boss", now && "now", spent && !now && "spent", gone && "gone", pick && "pickable", pick && softPick && "soft", figures.some((f) => f.id === selectedId) && "chosen"].filter(Boolean).join(" ")}>
              <button className="desk-mate-hit" aria-label={name} disabled={!pick && !first} onClick={() => (pick ? pick(g.id) : onSelect(first.id))} />
              {hits?.filter((b) => g.figureIds.includes(b.id)).map((b) => <i key={b.key} className={`desk-lit ${b.kind}`} style={{ animationDelay: `${b.delay}ms` }} />)}
              <Art face={face} className="desk-art" />
              <span className="desk-mate-name">
                <b>{name}</b>
                {tokensOf(g) > 1 && !noOwnActivation(g) && (
                  <span className="desk-dots" title={`这一轮已激活 ${usedOf(g)}/${tokensOf(g)} 次`}>
                    {Array.from({ length: tokensOf(g) }, (_, i) => (
                      <i key={i} className={i < tokensOf(g) - usedOf(g) ? "on" : undefined} />
                    ))}
                  </span>
                )}
                {figures.length === 1 && first && <Ails figure={first} pkg={pkg} />}
              </span>
              <span className="desk-mate-hp">
                {figures.map((f) => {
                  const hp = hpOf(f, face);
                  const bar = <DeskBar kind="hp" now={f.defeated ? 0 : hp.now} max={hp.max} whole={figures.length > 1} />;
                  if (figures.length === 1)
                    return (
                      <span key={f.id} className="desk-num">
                        {bar}
                        <b>{hp.now}</b>
                      </span>
                    );
                  const doing = act?.figureId === f.id ? "正在行动" : act && waiting?.has(f.id) ? "还没行动" : null;
                  return (
                    <button key={f.id} className={act?.figureId === f.id ? "now" : undefined} title={[`${figureNo(f)} 号`, f.defeated ? "已击败" : `生命 ${hp.now}/${hp.max}`, doing].filter(Boolean).join("，")} onClick={() => (pick ? pick(g.id) : onSelect(f.id))}>
                      {bar}
                    </button>
                  );
                })}
              </span>
              {hero && (
                <span className="desk-mate-more">
                  {endurance !== null && (
                    <span className={hero.strain ? "tired" : undefined}>
                      <Brim id={hero.id} hits={hits} />
                      疲劳 <b>{hero.strain}/{endurance}</b>
                    </span>
                  )}
                  <span>
                    速度 <b>{hero.speed ?? face?.speed}</b>
                  </span>
                  {xp?.[g.heroId!] != null && (
                    <span>
                      经验 <b>{xp[g.heroId!]}</b>
                    </span>
                  )}
                </span>
              )}
            </li>
          );
        })}
      </ul>
      {away.length > 0 && (
        <button className="desk-more" aria-expanded={all} onClick={() => setAll(!all)}>
          {all ? "收起" : `场下 ${away.length}\u00a0组`}
        </button>
      )}
    </section>
  );
}

const CONNECTION: Record<ConnectionState, string> = { connecting: "连接中", online: "已连接", reconnecting: "重新连接中", offline: "已断开" };

/** 单独成一块：宽屏上没有它，那时涨的数不能留到窗口变窄了才亮。 */
function Tally({ now, limit }: { now: number; limit: string }) {
  const rise = useRise(now);
  return (
    <b className={rise.up ? "desk-tally up" : "desk-tally"} onAnimationEnd={rise.done}>
      {now}
      {limit.startsWith("/") ? limit : limit && <small>{limit}</small>}
    </b>
  );
}

/** 左上：任务名、目标和进度，底下挂着最近一件事。点名字看简报和任务说明，点最近一件事看全部记录。窄屏先收成一行。 */
export function GoalPanel({ name, tally, crossed, connection, narrow, files, goals, last, log, onLog }: { /** 战报摊开、收起时说一声。 */ onLog?: (open: boolean) => void; name: string; /** 自己这边做到哪儿：手机上目标收着，写在任务名后面。 */ tally?: ReturnType<typeof tallyOf>; /** 那个目标正在划掉。 */ crossed?: boolean; connection: ConnectionState; narrow: boolean; files: ReactNode; goals: ReactNode; last: string[]; log: ReactNode }) {
  const [open, setOpen] = useState<"files" | "log" | "goals" | null>(null);
  const flip = (what: "files" | "log" | "goals") => setOpen((v) => (v === what ? null : what));
  const box = useDismiss<HTMLElement>(narrow && open !== null, () => setOpen(null));
  // 宽屏上点开的目标留着，一边看一边走；只有 Esc 和再点一下收起。
  useEffect(() => {
    if (narrow || !open) return;
    const esc = (e: KeyboardEvent) => e.key === "Escape" && setOpen(null);
    document.addEventListener("keydown", esc);
    return () => document.removeEventListener("keydown", esc);
  }, [narrow, open]);
  useEffect(() => {
    onLog?.(open === "log");
  }, [open]);
  const tight = narrow && !open ? tally : null;
  return (
    <section className={open ? `desk-goal open ${open}` : "desk-goal"} ref={box} data-cover>
      <button className="desk-mission" aria-expanded={open === (narrow ? "goals" : "files")} onClick={() => flip(narrow ? "goals" : "files")}>
        <i className={`conn ${connection}`} title={CONNECTION[connection]} />
        {/* 数的那样没有短名字时，任务名让给它。 */}
        {!tight?.long && <strong>{name}</strong>}
        {tight && (
          <>
            <span className={tight.long ? "desk-tally-name long" : "desk-tally-name"}>{crossed ? <s className="goal-out">{tight.name}</s> : tight.name}</span>
            <Tally now={tight.now} limit={tight.limit} />
          </>
        )}
        <IconChevron size={14} />
      </button>
      {(!narrow || open) && (
        <>
          {(narrow || open === "files") && files}
          {open !== "log" && goals}
          {last.length > 0 && (
            <button className="desk-last" aria-expanded={open === "log"} onClick={() => flip("log")}>
              {open === "log" ? "收起记录" : last.map((s, i) => <span key={i}>{s}</span>)}
            </button>
          )}
          {open === "log" && <div className="desk-log">{log}</div>}
        </>
      )}
    </section>
  );
}

/**
 * 换人时在图上亮一块牌：轮到谁。一秒多自己收，不接点击，底下的格子照样点得到。
 * told：回合横幅正写着谁先手，不再说一遍。wait：战斗画面或剧情还开着，对方可能已经走完了，等它们收了再亮。
 */
export function TurnCall({ line, name, told, wait }: { line: Headline; name: (s: Seat) => string; told: boolean; wait: boolean }) {
  const now = line.seat && `${line.seat} ${line.mine}`;
  const was = useRef(now);
  const [call, setCall] = useState<{ n: number; seat: Seat; mine: boolean; text: string } | null>(null);
  useEffect(() => {
    if (told || wait) setCall(null);
    if (wait || was.current === now) return;
    was.current = now;
    setCall((c) => (told || !line.seat ? null : { n: (c?.n ?? 0) + 1, seat: line.seat, mine: line.mine, text: line.mine ? line.who : `轮到${name(line.seat)}` }));
  }, [now, told, wait]);
  if (!call) return null;
  // 正上方那句已经念给读屏的人听了，这里只给眼睛看。
  return (
    <div key={call.n} className={["desk-call", call.seat, call.mine && "mine"].filter(Boolean).join(" ")} aria-hidden onAnimationEnd={(e) => e.target === e.currentTarget && setCall(null)}>
      {call.text}
    </div>
  );
}

/** 右上角的工具键：看法、声音、修正都收在里面。骰卡收起后的按钮也放到这里，所以一直挂着，只是藏起来。 */
export function ToolMenu({ children, onSlot }: { children: ReactNode; onSlot: (el: HTMLElement | null) => void }) {
  const [open, setOpen] = useState(false);
  const box = useDismiss<HTMLDivElement>(open, () => setOpen(false));
  const pop = useRef<HTMLDivElement>(null);
  // 骰卡的按钮是从别处搬进来的，点它在 React 里不经过这里，所以听原生的。转视角、静音常要连着点，不收。
  useEffect(() => {
    const el = pop.current!;
    const done = (e: MouseEvent) => (e.target as Element).closest("button") && !(e.target as Element).closest("[data-stay]") && setOpen(false);
    el.addEventListener("click", done);
    return () => el.removeEventListener("click", done);
  }, []);
  return (
    <div className="desk-tools" ref={box}>
      <button className="desk-icon" title="工具" aria-expanded={open} onClick={() => setOpen(!open)}>
        <DeskIcon name="tools" />
      </button>
      <div className="desk-pop" ref={pop} hidden={!open}>
        {children}
        <span className="desk-slot" ref={onSlot} />
      </div>
    </div>
  );
}

/** 聊天入口：没打开时写几条没看。面板一直挂着，收起来打了一半的字也还在。 */
export function ChatEntry({ view, children }: { view: TableView; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const box = useDismiss<HTMLDivElement>(open, () => setOpen(false));
  const newest = Math.max(0, ...view.chat.map((c) => Date.parse(c.at)));
  const [seen, setSeen] = useState(newest);
  useEffect(() => {
    if (open) setSeen(newest);
  }, [open, newest]);
  const fresh = open ? 0 : view.chat.filter((c) => Date.parse(c.at) > seen && c.seat !== view.you).length;
  return (
    <div className="desk-tools" ref={box}>
      <button className={fresh ? "desk-icon fresh" : "desk-icon"} title="聊天" aria-expanded={open} onClick={() => setOpen(!open)}>
        <DeskIcon name="chat" />
        {fresh > 0 && <b>{fresh}</b>}
      </button>
      <div className={open ? "desk-pop desk-chat" : "desk-pop desk-chat shut"} inert={!open}>
        {children}
      </div>
    </div>
  );
}
