// 常驻的任务目标：双方各自怎么赢、还差多少，加上地图上打得坏的物件各剩多少生命。

import { otherSeat, type Seat, type TableView, type Token, type TokenDef } from "../api/types";
import { storyZh } from "../campaign/story";
import { tokenLook, tokenName } from "./labels";
import { iconInk, TOKEN_ICONS, tokenIconKind } from "./tokenIcons";
import { assetUrl } from "../api/rest";

/** 地图上有生命的标记按名字归在一起；生命一样的合写一次，受伤的排前面。 */
export function breakables(view: TableView, tokenDefs: Map<string, TokenDef>): { name: string; ids: string[]; left: number; hp: { now: number; max: number; count: number }[] }[] {
  type Group = { ids: string[]; hp: Map<string, { now: number; max: number; count: number }> };
  const groups = new Map<string, Group>();
  for (const t of view.tokens) {
    // 盖着的不说是什么；打满伤害还留在原地的不算剩下的。
    if (t.health == null || !t.faceUp || t.incapacitated) continue;
    const now = Math.max(0, t.health - (t.damage ?? 0));
    const name = tokenName(t, t.defId ? tokenDefs.get(t.defId) : undefined);
    const group: Group = groups.get(name) ?? { ids: [], hp: new Map() };
    const key = `${now}/${t.health}`;
    group.hp.set(key, { now, max: t.health, count: (group.hp.get(key)?.count ?? 0) + 1 });
    group.ids.push(t.id);
    groups.set(name, group);
  }
  return [...groups].map(([name, { ids, hp }]) => {
    const list = [...hp.values()].sort((a, b) => a.now / a.max - b.now / b.max);
    return { name, ids, left: ids.length, hp: list };
  });
}

/** 英雄里已经负伤（或退出）的有几位；不是战役就没有。 */
export function woundedHeroes(view: TableView, isHero: (unitDefId: string) => boolean): { down: number; all: number } | null {
  const heroes = view.mode === "campaign" ? view.figures.filter((f) => f.owner === "p2" && isHero(f.unitDefId)) : [];
  if (!heroes.length) return null;
  return { down: heroes.filter((f) => f.flags.wounded || f.flags.withdrawn || f.defeated).length, all: heroes.length };
}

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

/** onSeek：指着（或点了）目标里的一种东西，地图上把这几个框出来；hold 是点的，手指抬起后还要留一会儿。 */
export function GoalBoard({ view, me, name, tokenDefs, isHero, onSeek }: { view: TableView; me: Seat; name: (s: Seat) => string; tokenDefs: Map<string, TokenDef>; isHero: (unitDefId: string) => boolean; onSeek: (ids: string[] | null, hold?: boolean) => void }) {
  const objectives = view.story?.objectives ?? [];
  const progress = view.story?.progress ?? [];
  const sides = [me, otherSeat(me)].filter((s) => objectives.some((o) => o.seat === s) || progress.some((p) => p.seat === s));
  if (!sides.length) return null;
  const things = breakables(view, tokenDefs);
  // 指挥官方的进度服务器给了就以它为准；没给时把“几位英雄负伤”这个大家都看得见的数写出来。
  const wounded = progress.some((p) => p.seat === "p1") ? null : woundedHeroes(view, isHero);
  return (
    <section className="goals" aria-label="任务目标">
      {sides.map((s) => (
        <div key={s} className={`goal-side ${s}`}>
          <h4>{name(s)}</h4>
          <div>
            {objectives
              .filter((o) => o.seat === s)
              .map((o) => (
                <p key={o.id}>{storyZh(o)}</p>
              ))}
            {progress
              .filter((p) => p.seat === s)
              .map((p, i) => (
                <p key={i} className="goal-count">
                  {storyZh(p.label)}
                  <b>
                    {p.done}/{p.total}
                  </b>
                  <span className="goal-bar">
                    <i style={{ width: `${p.total > 0 ? Math.min(100, (p.done / p.total) * 100) : 0}%` }} />
                  </span>
                </p>
              ))}
          </div>
        </div>
      ))}
      {(things.length > 0 || wounded) && (
        <ul className="goal-facts">
          {things.map((g) => {
            const token = view.tokens.find((t) => t.id === g.ids[0]);
            return (
              <li key={g.name}>
                <button
                  className="goal-seek"
                  onPointerEnter={(e) => e.pointerType === "mouse" && onSeek(g.ids)}
                  onPointerLeave={(e) => e.pointerType === "mouse" && onSeek(null)}
                  onClick={(e) => {
                    onSeek(g.ids, true);
                    // 手机上地图在目标下面，可能只露出一截。
                    e.currentTarget.closest(".table")?.querySelector(".board")?.scrollIntoView({ block: "nearest", behavior: "smooth" });
                  }}
                >
                  <Glyph token={token} def={token?.defId ? tokenDefs.get(token.defId) : undefined} />
                  <span>
                    {g.name}还剩 <b>{g.left}</b> 个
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
