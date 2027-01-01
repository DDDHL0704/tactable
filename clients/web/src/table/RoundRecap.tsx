import { useEffect, useState, type ReactNode } from "react";
import type { ContentPackage, Seat, UnitDef } from "../api/types";
import { skin } from "../campaign/StoryParts";
import { playCue } from "../ui/sound";
import type { Storybook } from "../campaign/story";
import { zhName } from "./labels";
import type { Recap } from "./recap";
import { Portrait } from "./stageParts";

const MOST_CARDS = 4;
/** 落定过的那几次换轮：被别的窗口挡住又露出来时，不再合一遍、响一遍。 */
const struck = new WeakSet<Recap>();

/** 横在地图中间的一道：第几回合、谁先手，下面是这次换轮变了什么。几秒后自己收，点一下马上收（hold 时常驻，给样例页截图用）。 */
export function RoundRecap({ recap, pkg, units, seat, seatName, book, topInset = 0, hold, quick, onDone }: {
  recap: Recap;
  pkg: Pick<ContentPackage, "cards">;
  units: Map<string, UnitDef>;
  seat: Seat | null;
  seatName: (s: Seat) => string;
  book?: Storybook | null;
  /** 状态条盖住地图上沿多少像素：摆在它下面剩下的地方的正中。 */
  topInset?: number;
  hold?: boolean;
  /** 新的演法：一秒出头就淡掉，点得穿，不挡下面的格子。 */
  quick?: boolean;
  onDone?: () => void;
}) {
  const [fresh] = useState(() => Boolean(quick) && recap.at !== "end" && !struck.has(recap));
  useEffect(() => {
    if (!fresh || struck.has(recap)) return;
    struck.add(recap);
    if (!document.hidden) playCue("toll");
  }, []);
  const s = skin(book, seat, hold ? "round-banner hold" : quick ? `round-banner quick${fresh ? " struck" : ""}` : "round-banner");
  const card = (id: string) => { const c = pkg.cards.find((x) => x.id === id); return c ? zhName(c) : null; };
  const rows: [string, ReactNode][] = [];
  if (recap.threat) {
    const { from, to } = recap.threat;
    rows.push(["威胁", <span key="t">{from} → <b>{to}</b></span>]);
  }
  if (recap.scores.length) rows.push(["得分", recap.scores.map((x) => <span key={x.seat} className={x.seat}>{seatName(x.seat)} {x.to > x.from ? "+" : "−"}{Math.abs(x.to - x.from)}，共 <b>{x.to}</b></span>)]);
  if (recap.arrivals.length)
    rows.push(["增援", recap.arrivals.map((a) => {
      const u = units.get(a.unitDefId);
      const name = u ? zhName(u) : "?";
      const who = { name, image: u?.image ?? null, seat: a.owner, color: null, left: 0, max: 0, conditions: [], end: "击败" as const };
      return <span key={`${a.owner} ${a.unitDefId}`} className="rb-unit"><Portrait who={who} />{name}{a.n > 1 && <b>×{a.n}</b>}</span>;
    })]);
  for (const r of recap.ready) {
    const names = r.defIds.map(card).filter((n) => n !== null);
    const shown = names.length > MOST_CARDS + 1 ? names.slice(0, MOST_CARDS) : names;
    if (names.length) rows.push(["就绪", <span key={r.seat} className={r.seat}>{seatName(r.seat)}的{shown.join("、")}{shown.length < names.length && ` 等 ${names.length} 张牌`}</span>]);
  }
  return (
    <div
      key={`${recap.round} ${recap.at}`}
      className={s.className}
      style={{ ...s.style, top: `calc(50% + ${topInset / 2}px)`, animationDuration: `${quick ? 1.2 : Math.min(6.5, 2.6 + rows.length * 1.1)}s` }}
      role="status"
      onClick={onDone}
      onAnimationEnd={(e) => e.target === e.currentTarget && onDone?.()}
    >
      <p className="rb-no">
        第 <b>{recap.round}</b> 回合{recap.at === "end" && "结束"}
        {recap.first && <span className={`rb-first ${recap.first}`}>{seatName(recap.first)}先手</span>}
      </p>
      {rows.length > 0 && (
        <dl className="rb-rows">
          {rows.map(([name, what], i) => (
            <div key={i}>
              <dt>{name !== rows[i - 1]?.[0] && name}</dt>
              <dd>{what}</dd>
            </div>
          ))}
        </dl>
      )}
    </div>
  );
}
