// 牌架：升级和商店共用。点牌只是选中，学不学、买不买在底座的键上。
// 架上是自己排的中文牌面，扫一眼就知道哪张干什么；原图是外文小字，只在选中以后给。

import { memo, useState } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef } from "../api/types";
import { origName, zhName } from "../table/labels";
import { useDismiss } from "../ui/dismiss";

const nameOf = (card: CardDef | undefined, id: string) => (card ? zhName(card) : id);

/** 一张牌的图；没有图就只剩底色，名字另写。 */
export const CardArt = ({ card }: { card: CardDef | undefined }) => (card?.image ? <img src={assetUrl(card.image)} alt="" loading="lazy" draggable={false} /> : null);

/** 牌面文字：先中文后原文，一段一行；【伤害】这类词加粗去掉括号，引号里的闲话压淡，架上不写。 */
function CardText({ card }: { card: CardDef | undefined }) {
  const text = card?.textZh?.trim() || card?.text?.trim();
  if (!text) return null;
  return (
    <span className="rack-text">
      {text.split(/\n+/).map((line, i) => (
        <span key={i} className={/^[“"'‘]/.test(line) ? "aside" : undefined}>
          {line.split(/【(.+?)】/).map((part, k) => (k % 2 ? <b key={k}>{part}</b> : part))}
        </span>
      ))}
    </span>
  );
}

/** 原图，点了铺满屏幕看，再点哪里都收回去。没有图就不占地方。 */
function Original({ card, className }: { card: CardDef | undefined; className: string }) {
  const [open, setOpen] = useState(false);
  const ref = useDismiss<HTMLDivElement>(open, () => setOpen(false));
  if (!card?.image) return null;
  return (
    <>
      <button type="button" className={className} aria-label="放大原牌" onClick={() => setOpen(true)}>
        <CardArt card={card} />
      </button>
      {open && (
        <div ref={ref} className="rack-zoom" onClick={() => setOpen(false)}>
          <CardArt card={card} />
        </div>
      )}
    </>
  );
}

/** tag 写在牌头：拿得到写价钱，拿不到写差什么。 */
export type RackCard = { id: string; tag: string; open?: boolean };

type TileProps = RackCard & { card: CardDef | undefined; on: boolean; dim: boolean; onPick: (id: string) => void };

/** 只收牌号、牌头那句和选中没有：点另一张时只重画新旧两张。 */
const RackTile = memo(function RackTile({ id, tag, card, on, dim, onPick }: TileProps) {
  return (
    <li className={[on && "on", dim && "dim"].filter(Boolean).join(" ") || undefined}>
      <button type="button" className="rack-card" aria-pressed={on} title={card ? origName(card) : undefined} onClick={() => onPick(id)}>
        <span className="rack-head">
          <em>{tag}</em>
          <strong>{nameOf(card, id)}</strong>
        </span>
        <CardText card={card} />
      </button>
      {/* 手机上没有右边那块屏幕：选中的牌就地摊开，原图缩在角上。 */}
      {on && <Original card={card} className="rack-corner" />}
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

/** 选中的那张：原图和全文。off 是不在架上的（已经有的）：手机上架子里摊不开它，就摆在架子上面。 */
export function BigCard({ id, card, off }: { id: string; card: CardDef | undefined; off: boolean }) {
  return (
    <article className={off ? "rack-big off" : "rack-big"}>
      <Original card={card} className="rack-face" />
      <h3>{nameOf(card, id)}</h3>
      <CardText card={card} />
    </article>
  );
}
