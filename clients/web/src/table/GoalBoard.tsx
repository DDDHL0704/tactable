// 常驻的任务目标：双方各自怎么赢、还差多少，加上地图上打得坏的物件各剩多少生命。

import { Fragment, useEffect, useReducer, useRef, useState, type MouseEvent, type PointerEvent, type ReactNode } from "react";
import { otherSeat, type Seat, type TableView, type Token, type TokenDef } from "../api/types";
import { goalKey, storyZh } from "../campaign/story";
import type { GoalLine } from "./deeds";
import { instant } from "./follow";
import { breakables, countedBy, countLimit, countName, goalCounts, goalsGone, type guarded, woundedHeroes } from "./goals";
import { tokenLook, tokenName } from "./labels";
import { jumped } from "./moments";
import { moving } from "./skin";
import { iconInk, TOKEN_ICONS, tokenIconKind } from "./tokenIcons";
import { assetUrl } from "../api/rest";

/** 地图上画的那个小图标，目标里照样画一个，两边对得上。 */
function Glyph({ token, def }: { token: Token | undefined; def: TokenDef | undefined }) {
  if (!token) return null;
  const look = tokenLook(token, def);
  const kind = look.image ? null : tokenIconKind(def);
  return (
    <span className="token-art mini" style={{ ["--tok" as string]: look.color }}>
      {look.image ? (
        <img src={assetUrl(look.image)} alt="" draggable={false} />
      ) : kind ? (
        <svg viewBox="0 0 24 24" aria-hidden="true">
          <path className="token-icon" d={TOKEN_ICONS[kind]} stroke={iconInk(look.color)} />
        </svg>
      ) : (
        <b>{tokenName(token, def).slice(0, 1)}</b>
      )}
    </span>
  );
}

/** 数字比上次大了就是 true，闪完用 done 收掉；新的演法里少了也亮。刚打开桌面时已经有的进度不算。 */
export function useRise(now: number) {
  const was = useRef(now);
  const [up, setUp] = useState(false);
  useEffect(() => {
    if (now > was.current || (moving() && now < was.current)) setUp(true);
    was.current = now;
  }, [now]);
  return { up, done: () => setUp(false) };
}

/** 划掉的那句留这么久，再换成新的。 */
const CROSS_MS = 560;
const NONE: ReadonlySet<string> = new Set();

/**
 * 目标换了：旧的在原来那一行划掉，过一会儿才换成新的；地图还在演、被剧情盖着时（hold）先不动，露出来再划。
 * 撤销、重连、换了座位、快速结算都直接换。新目标数的是地图上哪几个，换好了交给 onNew 框一下。
 */
export function useGoals(live: TableView, hold: boolean, motion: boolean, onNew: (tokenIds: string[]) => void): { view: TableView; crossed: ReadonlySet<string> } {
  const ref = useRef({ live, shown: live, since: 0, news: [] as string[] });
  const [, redraw] = useReducer((n: number) => n + 1, 0);
  const r = ref.current;
  const now = performance.now();
  if (r.live !== live) {
    if (!motion || instant() || jumped(r.live, live) || r.live.you !== live.you) r.shown = live;
    // 正划着又换了一次：先到上一次换成的，再从它划起，中间那条不漏掉。
    else if (r.since && goalsGone(r.live, live).length) Object.assign(r, { shown: r.live, since: 0 });
    r.live = live;
  }
  const gone = goalsGone(r.shown, live);
  if (!gone.length || (r.since && now - r.since >= CROSS_MS)) {
    if (gone.length) {
      const had = new Set((r.shown.story?.objectives ?? []).map(goalKey));
      r.news = (live.story?.objectives ?? []).filter((o) => !had.has(goalKey(o))).flatMap((o) => (o.counts ?? []).flatMap((c) => c.tokenIds ?? []));
    }
    Object.assign(r, { shown: live, since: 0 });
  } else if (hold) r.since = 0;
  else r.since ||= now;
  const { since } = r;
  useEffect(() => {
    if (!since) return;
    const t = window.setTimeout(redraw, since + CROSS_MS - performance.now() + 5);
    return () => window.clearTimeout(t);
  }, [since]);
  useEffect(() => {
    if (r.news.length) onNew(r.news.splice(0));
  });
  return { view: r.shown, crossed: since ? new Set(gone) : NONE };
}

/** 一条进度：涨了那一行亮一下。数的东西还在地图上就能点着找；没写是哪几个、或者全没了，就是一行字。 */
function Count({ label, done, total, main, seek }: { label: ReactNode; done: number; total: number; main: boolean; seek?: object }) {
  const rise = useRise(done);
  const look = ["goal-count", main && "main", rise.up && "up"].filter(Boolean).join(" ");
  const line = (
    <>
      <span>{label}</span>
      <b>
        {done}/{total}
      </b>
      <span className="goal-bar">
        <i style={{ width: `${total > 0 ? Math.min(100, (done / total) * 100) : 0}%` }} />
      </span>
    </>
  );
  return seek ? (
    <button className={`goal-seek ${look}`} onAnimationEnd={rise.done} {...seek}>
      {line}
    </button>
  ) : (
    <p className={look} onAnimationEnd={rise.done}>
      {line}
    </p>
  );
}

/** 目标里数得出来的一样：现在几个紧挨着要到几个。够了变绿；几枚还在图上的能点着找。 */
function Tell({ label, now, limit, met, main, seek }: { label: ReactNode; now: number; limit: string; met: boolean; main: boolean; seek?: object }) {
  const rise = useRise(now);
  const look = ["goal-count goal-tell", main && "main", rise.up && "up"].filter(Boolean).join(" ");
  const line = (
    <>
      <b className={met ? "met" : undefined}>
        {now}
        {limit && <small>{limit}</small>}
      </b>
      <span>{label}</span>
    </>
  );
  return seek ? (
    <button className={`goal-seek ${look}`} onAnimationEnd={rise.done} {...seek}>
      {line}
    </button>
  ) : (
    <p className={look} onAnimationEnd={rise.done}>
      {line}
    </p>
  );
}

/** 比较两句是不是同一句：句尾有没有句号不算。 */
const plain = (text: string) => text.trim().replace(/。$/, "");

/** onSeek：指着（或点了）目标里的一种东西，地图上把这几个框出来；hold 是点的，手指抬起后还要留一会儿。 */
export function GoalBoard({ view, me, name, tokenDefs, isHero, guard, lines = [], crossed = NONE, onSeek }: { /** 正在划掉的几条（goalKey）。 */ crossed?: ReadonlySet<string>; /** 能动手完成的目标：现在做得了没有，还差什么。 */ lines?: GoalLine[]; view: TableView; me: Seat; name: (s: Seat) => string; tokenDefs: Map<string, TokenDef>; isHero: (unitDefId: string) => boolean; guard?: ReturnType<typeof guarded>; onSeek: (ids: string[] | null, hold?: boolean) => void }) {
  const objectives = view.story?.objectives ?? [];
  const progress = view.story?.progress ?? [];
  // 打开桌面时就在的目标不算新的。
  const known = useRef(new Set(objectives.map(goalKey)));
  /** 剧本常沿用原编号换内容，所以连文字一起认。 */
  const old = (o: (typeof objectives)[number]) => known.current.has(goalKey(o));
  const said = (o: (typeof objectives)[number] | undefined, text: string) => (o && crossed.has(goalKey(o)) ? <s className="goal-out">{text}</s> : text);
  const sides = [me, otherSeat(me)].filter((s) => objectives.some((o) => o.seat === s) || progress.some((p) => p.seat === s));
  if (!sides.length) return null;
  const things = breakables(view, tokenDefs);
  // 指挥官方的进度服务器给了就以它为准；没给时把“几位英雄负伤”这个大家都看得见的数写出来。
  const wounded = progress.some((p) => p.seat === "p1") || objectives.some((o) => o.counts?.some((c) => c.kind === "wounded")) ? null : woundedHeroes(view, isHero);
  const seeking = (ids: string[]) => ({
    onPointerEnter: (e: PointerEvent) => e.pointerType === "mouse" && onSeek(ids),
    onPointerLeave: (e: PointerEvent) => e.pointerType === "mouse" && onSeek(null),
    onClick: (e: MouseEvent) => {
      onSeek(ids, true);
      // 手机上地图在目标下面，可能只露出一截。
      e.currentTarget.closest(".table")?.querySelector(".board")?.scrollIntoView({ block: "nearest", behavior: "smooth" });
    },
  });
  return (
    <section className="goals" aria-label="任务目标">
      {sides.map((s) => {
        const goals = objectives.filter((o) => o.seat === s);
        const counts = progress.filter((p) => p.seat === s);
        // 进度没有另起名字时就是目标原文：数字直接跟在目标后面，不写两遍。
        const same = (text: string, list: { text: string; textZh?: string | null }[]) => list.some((x) => plain(storyZh(x)) === plain(text));
        const row = (o: (typeof goals)[number], c: ReturnType<typeof goalCounts>[number], label: string, main: boolean) => (
          <Tell key={`${main ? goalKey(o) : o.id}:${label}`} label={main ? said(o, label) : label} now={c.current} limit={countLimit(c)} met={c.missing === 0} main={main} seek={c.tokenIds?.length || (c.direction === "down" && c.figureIds?.length) ? seeking(c.tokenIds?.length ? c.tokenIds : c.figureIds!) : undefined} />
        );
        const rows = (o: (typeof goals)[number]) => goalCounts(o, counts).map((c) => row(o, c, countName(c, (s) => `${name(s)}单位`), false));
        return (
          <div key={s} className={`goal-side ${s}`}>
            <h4>{name(s)}</h4>
            <div>
              {goals
                .filter((o) => !same(storyZh(o), counts.map((p) => p.label)))
                .map((o) => {
                  const tells = goalCounts(o, counts);
                  // 只有一样可数的，数就写在目标这一行；好几样的各写一行。
                  if (tells.length === 1 && old(o)) return row(o, tells[0], storyZh(o), true);
                  return (
                    <Fragment key={goalKey(o)}>
                      <p className={old(o) ? undefined : "goal-new"}>{said(o, storyZh(o))}</p>
                      {rows(o)}
                    </Fragment>
                  );
                })}
              {counts.map((p, i) => (
                <Fragment key={i}>
                  <Count label={said(goals.find((o) => same(storyZh(p.label), [o])), storyZh(p.label))} done={p.done} total={p.total} main={same(storyZh(p.label), goals)} seek={p.tokenIds?.length ? seeking(p.tokenIds) : undefined} />
                  {/* 目标原文由这一行带着，它另外数着的几样跟在下面。 */}
                  {goals.filter((o) => counts.findIndex((x) => same(storyZh(o), [x.label])) === i).flatMap(rows)}
                </Fragment>
              ))}
              {lines
                .filter((l) => l.seat === s)
                .map((l, _, all) => {
                  // 只有这一件、还做不了时，上面的目标原文说的就是它，只写还差什么。
                  const named = l.ready || (all.length > 1 && !same(l.label, goals));
                  if (!named && !l.lacks.length) return null;
                  return (
                    <button key={l.key} className={["goal-seek goal-deed", l.ready && "ready", l.wins && "win"].filter(Boolean).join(" ")} {...seeking([l.target.id])}>
                      {named && <span>{l.label}</span>}
                      {l.lacks.length > 0 && <span>{l.lacks.join("，")}</span>}
                    </button>
                  );
                })}
            </div>
          </div>
        );
      })}
      {(things.length > 0 || wounded || guard) && (
        <ul className="goal-facts">
          {things.map((g) => {
            const token = view.tokens.find((t) => t.id === g.ids[0]);
            return (
              <li key={g.name}>
                <button className="goal-seek" {...seeking(g.ids)}>
                  <Glyph token={token} def={token?.defId ? tokenDefs.get(token.defId) : undefined} />
                  <span>
                    {g.name}
                    {/* 上面的进度已经写了还差几个，就只写生命。 */}
                    {!countedBy(view, g) && (
                      <>
                        还剩 <b>{g.left}</b> 个
                      </>
                    )}
                  </span>
                  <span className="goal-hp">
                    生命
                    {g.hp.map((h) => (
                      <b key={`${h.now}/${h.max}`} className={h.now < h.max ? "hurt" : undefined}>
                        {h.now}/{h.max}
                        {h.count > 1 && <small>×{h.count}</small>}
                      </b>
                    ))}
                  </span>
                </button>
              </li>
            );
          })}
          {guard && (
            <li>
              <button className="goal-seek" {...seeking([guard.id])}>
                <span>{guard.name}</span>
                <span className="goal-hp">
                  生命
                  <b className={guard.now < guard.max ? "hurt" : undefined}>
                    {guard.now}/{guard.max}
                  </b>
                </span>
              </button>
            </li>
          )}
          {wounded && (
            <li>
              英雄负伤 <b className={wounded.down ? "hurt" : undefined}>{wounded.down}/{wounded.all}</b>
            </li>
          )}
        </ul>
      )}
    </section>
  );
}
