// 升级、商店两屏共用的几块：左边是谁、还剩多少，下面换人；已经有的牌排成一排。

import { useRef } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef } from "../api/types";
import { zhName } from "../table/labels";
import { CardArt } from "./CardRack";
import type { OwnedCard } from "./story";

/** heroId 为空的是指挥官方、团队：没有立绘，左边那块屏幕直接写名字和已有的牌。 */
export type Who = { id: string; name: string; image?: string | null; heroId: string | null };

/** 和上次画的比，多出来的是哪几个；第一次画、换了人看都不算。买到的牌和变了的数字靠它只动一下。 */
export function useArrived(who: string, ids: string[]): string[] {
  const key = ids.join("|");
  const last = useRef({ who, key, ids, fresh: [] as string[] });
  if (last.current.who !== who) last.current = { who, key, ids, fresh: [] };
  else if (last.current.key !== key) last.current = { who, key, ids, fresh: ids.filter((id) => !last.current.ids.includes(id)) };
  return last.current.fresh;
}

/** 牌多得要横着滚时，把刚拿到的那张带到眼前。 */
const reveal = (el: HTMLElement | null) => el?.scrollIntoView({ block: "nearest", inline: "nearest" });

/** 已经有的牌：英雄的排在底座里，带小图；没有立绘的写在左边那块屏幕上，只写名字。on 是选中的那件。 */
/** loose 是能装却没装的改装：标成橙的。 */
export function OwnCards({ who, own, cards, on, loose, onPick }: { who: Who; own: OwnedCard[]; cards: Map<string, CardDef>; on: string | null; loose?: string[]; onPick: (o: OwnedCard) => void }) {
  const fresh = useArrived(who.id, own.map((o) => o.id));
  return (
    <ul className={who.heroId ? "up-own" : "up-list"} aria-label={`${who.name}的牌`}>
      {own.map((o) => {
        const card = cards.get(o.cardDefId);
        return (
          <li key={o.id} data-at={`own:${o.id} own:${o.cardDefId}`} className={fresh.includes(o.id) ? "fresh" : undefined} ref={fresh.includes(o.id) ? reveal : undefined}>
            <button type="button" aria-pressed={o.id === on} onClick={() => onPick(o)}>
              {who.heroId && <CardArt card={card} />}
              <span>{card ? zhName(card) : o.cardDefId}</span>
              {loose?.includes(o.id) && <em className="own-loose">没装</em>}
            </button>
          </li>
        );
      })}
    </ul>
  );
}

export const Face = ({ who }: { who: Who }) => (who.image ? <img src={assetUrl(who.image)} alt="" draggable={false} /> : <i aria-hidden>{who.name.slice(0, 1)}</i>);

/** team 里的 can 是还有东西能拿的人，亮着；num 是各人自己的数，大家共用一份钱时不写；over 是物品带多了几件。 */
export type Mate = { who: Who; can: boolean; num?: number; over?: number };

/** 整理物品那一屏没有钱和经验，num 不给，名字下面就不写数。 */
export function WhoPanel({ me, num, unit = "", team, own, onWho }: { me: Who; num?: number; unit?: string; team: Mate[]; own?: React.ReactNode; onWho: (id: string) => void }) {
  const spent = useArrived(me.id, [String(num)]).length > 0;
  return (
    <aside className="up-who">
      <figure className={me.heroId ? "up-face" : "up-face class"}>
        {me.heroId && <Face who={me} />}
        <figcaption>
          <strong>{me.name}</strong>
          {num !== undefined && (
            <span>
              <b key={num} className={spent ? "tick" : undefined}>
                {num}
              </b>
              {unit}
            </span>
          )}
        </figcaption>
        {!me.heroId && own}
      </figure>
      {team.length > 1 && (
        <nav className="up-team">
          {team.map(({ who, can, num, over }) => (
            <button key={who.id} type="button" data-at={`who:${who.id}`} aria-pressed={who.id === me.id} aria-label={over ? `${who.name}，多带 ${over} 件` : num === undefined ? who.name : `${who.name}，${num} ${unit}`} className={can ? "can" : undefined} onClick={() => onWho(who.id)}>
              <Face who={who} />
              {num !== undefined && <b>{num}</b>}
              {Boolean(over) && <b className="over">多 {over}</b>}
            </button>
          ))}
        </nav>
      )}
    </aside>
  );
}
