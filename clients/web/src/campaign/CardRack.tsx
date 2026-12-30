// 牌架：升级和商店共用。点牌只是选中，学不学、买不买在底座的键上。

import { memo, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef } from "../api/types";
import { origName, zhName } from "../table/labels";

const nameOf = (card: CardDef | undefined, id: string) => (card ? zhName(card) : id);

/** 一张牌的图；没有图就只剩底色，名字在名牌上。 */
export const CardArt = ({ card }: { card: CardDef | undefined }) => (card?.image ? <img src={assetUrl(card.image)} alt="" loading="lazy" draggable={false} /> : null);

/** 牌面文字：先中文后原文，一段一行；【伤害】这类词加粗去掉括号，末尾引号里的闲话压淡。 */
export function CardText({ card }: { card: CardDef | undefined }) {
  const text = card?.textZh?.trim() || card?.text?.trim();
  if (!text) return null;
  return (
    <div className="rack-text">
      {text.split(/\n+/).map((line, i) => (
        <p key={i} className={/^[“"'‘]/.test(line) ? "aside" : undefined}>
          {line.split(/【(.+?)】/).map((part, k) => (k % 2 ? <b key={k}>{part}</b> : part))}
        </p>
      ))}
    </div>
  );
}

export type RackCard = { id: string; /** 价钱，只写数：单位在钱包和键上。 */ price: number; /** 这会儿拿得到。 */ open?: boolean; /** 拿不到的原因。 */ reason?: string };

type TileProps = RackCard & { card: CardDef | undefined; on: boolean; dim: boolean; onPick: (id: string) => void };

/** 只收牌号、价钱和选中没有：点另一张时只重画新旧两张。 */
const RackTile = memo(function RackTile({ id, price, reason, card, on, dim, onPick }: TileProps) {
  return (
    <li className={[on && "on", dim && "dim"].filter(Boolean).join(" ") || undefined}>
      <button type="button" className="rack-card" aria-pressed={on} title={card ? origName(card) : undefined} onClick={() => onPick(id)}>
        <CardArt card={card} />
        <span>
          <strong>{nameOf(card, id)}</strong>
          <em>{price}</em>
          {reason && <small>{reason}</small>}
        </span>
      </button>
      {/* 手机上选中的那张就地放大，全文排在右边；电脑上另有一块屏幕放大图，这里不显示。 */}
      {on && <CardText card={card} />}
    </li>
  );
});

/** view 是只能看的时候：没有哪张拿得到，也就不压暗。 */
export function CardRack({ list, cards, pick, view, onPick }: { list: RackCard[]; cards: Map<string, CardDef>; pick: string | null; view: boolean; onPick: (id: string) => void }) {
  return (
    <ul className="rack">
      {list.map((c) => (
        <RackTile key={c.id} {...c} card={cards.get(c.id)} on={c.id === pick} dim={!view && !c.open} onPick={onPick} />
      ))}
    </ul>
  );
}

/** 选中的那张：大图和全文。 */
export function BigCard({ id, card, children }: { id: string; card: CardDef | undefined; children?: ReactNode }) {
  return (
    <article className="rack-big" key={id}>
      <div className="rack-face">
        <CardArt card={card} />
      </div>
      <h3>{nameOf(card, id)}</h3>
      <CardText card={card} />
      {children}
    </article>
  );
}
