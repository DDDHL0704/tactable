// 常驻的任务目标：双方各自怎么赢、还差多少，加上地图上打得坏的物件各剩多少生命。

import type { MouseEvent, PointerEvent } from "react";
import { otherSeat, type Seat, type TableView, type Token, type TokenDef } from "../api/types";
import { storyZh } from "../campaign/story";
import { breakables, countedBy, type guarded, woundedHeroes } from "./goals";
import { tokenLook, tokenName } from "./labels";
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

/** 比较两句是不是同一句：句尾有没有句号不算。 */
const plain = (text: string) => text.trim().replace(/。$/, "");

/** onSeek：指着（或点了）目标里的一种东西，地图上把这几个框出来；hold 是点的，手指抬起后还要留一会儿。 */
export function GoalBoard({ view, me, name, tokenDefs, isHero, guard, onSeek }: { view: TableView; me: Seat; name: (s: Seat) => string; tokenDefs: Map<string, TokenDef>; isHero: (unitDefId: string) => boolean; guard?: ReturnType<typeof guarded>; onSeek: (ids: string[] | null, hold?: boolean) => void }) {
  const objectives = view.story?.objectives ?? [];
  const progress = view.story?.progress ?? [];
  const sides = [me, otherSeat(me)].filter((s) => objectives.some((o) => o.seat === s) || progress.some((p) => p.seat === s));
  if (!sides.length) return null;
  const things = breakables(view, tokenDefs);
  // 指挥官方的进度服务器给了就以它为准；没给时把“几位英雄负伤”这个大家都看得见的数写出来。
  const wounded = progress.some((p) => p.seat === "p1") ? null : woundedHeroes(view, isHero);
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
        return (
          <div key={s} className={`goal-side ${s}`}>
            <h4>{name(s)}</h4>
            <div>
              {goals
                .filter((o) => !same(storyZh(o), counts.map((p) => p.label)))
                .map((o) => (
                  <p key={o.id}>{storyZh(o)}</p>
                ))}
              {counts.map((p, i) => {
                const main = same(storyZh(p.label), goals) ? "goal-count main" : "goal-count";
                const line = (
                  <>
                    <span>{storyZh(p.label)}</span>
                    <b>
                      {p.done}/{p.total}
                    </b>
                    <span className="goal-bar">
                      <i style={{ width: `${p.total > 0 ? Math.min(100, (p.done / p.total) * 100) : 0}%` }} />
                    </span>
                  </>
                );
                // 数的东西还在地图上就能点着找；没写是哪几个、或者全没了，就是一行字。
                return p.tokenIds?.length ? (
                  <button key={i} className={`goal-seek ${main}`} {...seeking(p.tokenIds)}>
                    {line}
                  </button>
                ) : (
                  <p key={i} className={main}>
                    {line}
                  </p>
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
