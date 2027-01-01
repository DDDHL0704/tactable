// 牌架：升级和商店共用。点牌只是选中，学不学、买不买在底座的键上。
// 架上是自己排的中文牌面，扫一眼就知道哪张干什么；原图是外文小字，只在选中以后给。

import { Fragment, memo, useState, type CSSProperties, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, ContentPackage } from "../api/types";
import { origName, zhName } from "../table/labels";
import { DiceRow, SurgeIcon } from "../table/UnitStats";
import { Words } from "../table/Words";
import { useDismiss } from "../ui/dismiss";

const nameOf = (card: CardDef | undefined, id: string) => (card ? zhName(card) : id);
/** 名字有几个字宽，字母数字算半个多一点：长的缩小一号，尽量不折行，正文才不会被顶出牌边。 */
export const wide = (name: string) => [...name].reduce((n, c) => n + (c > "\u00ff" ? 1 : 0.55), 0);

/** 一张牌的图；没有图就只剩底色，名字另写。 */
export const CardArt = ({ card }: { card: CardDef | undefined }) => (card?.image ? <img src={assetUrl(card.image)} alt="" loading="lazy" draggable={false} /> : null);

/** 已经画成骰子和槽的那几句不再用字写一遍；架上连只列特性的也省掉。 */
const DRAWN = /攻击骰池|改装槽/;
const BRIEF = /攻击骰池|改装槽|^\s*特性/;
const without = (text: string, drop: RegExp) =>
  text
    .split(/\n+/)
    .map((line) => line.split(/(?<=。)/).filter((s) => !drop.test(s)).join(""))
    .filter((line) => line.trim())
    .join("\n");

/** 牌面文字：先中文后原文，一段一行；【伤害】这类词加粗去掉括号，行首花几个电画成闪电，引号里的闲话压淡，架上不写。 */
/** words：里面的词能点开看解释。整张牌是个按钮时不行。 */
export function CardText({ card, drop, words }: { card: CardDef | undefined; drop?: RegExp; words?: boolean }) {
  const full = card?.textZh?.trim() || card?.text?.trim();
  const text = full && (drop ? without(full, drop) : full);
  if (!text) return null;
  return (
    <span className="rack-text">
      {text.split(/\n+/).map((line, i) => {
        const cost = /^((?:【电】)+)[：:]?/.exec(line);
        const aside = /^[“"'‘]/.test(line);
        const said = (part: string) => (words && !aside ? <Words>{part}</Words> : part);
        return (
          <span key={i} className={aside ? "aside" : undefined}>
            {cost && (
              <i className="rack-surge" role="img" aria-label={`${cost[1].length / 3} 点电`}>
                {Array.from({ length: cost[1].length / 3 }, (_, k) => (
                  <SurgeIcon key={k} />
                ))}
              </i>
            )}
            {line
              .slice(cost?.[0].length ?? 0)
              .split(/【(.+?)】/)
              .map((part, k) => (k % 2 ? <b key={k}>{said(part)}</b> : <Fragment key={k}>{said(part)}</Fragment>))}
          </span>
        );
      })}
    </span>
  );
}

/** 打人用什么骰子、有几个改装槽；不是武器就没有。槽另外画的时候从 children 给，给空的就不写。 */
export function Specs({ card, pkg, children }: { card: CardDef | undefined; pkg: Pick<ContentPackage, "dice">; children?: ReactNode }) {
  const w = card?.weapon;
  if (!w) return null;
  return (
    <span className="rack-specs">
      {w.attack && (
        <>
          {w.attack.type === "melee" ? "近战" : "远程"}
          <DiceRow pkg={pkg} ids={w.attack.dice} />
        </>
      )}
      {children !== undefined ? children : Boolean(w.modificationSlots) && <span>改装槽 {w.modificationSlots}</span>}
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

/** tag 写在牌头：拿得到写价钱，拿不到写差什么；was 是减价前的价钱，划掉。 */
export type RackCard = { id: string; tag: string; was?: number; open?: boolean };

/** goods 是在摆物品：原图上有画，截出来放在牌头，下面接骰子和效果。 */
type Goods = Pick<ContentPackage, "dice"> | null | undefined;
type TileProps = RackCard & { card: CardDef | undefined; on: boolean; dim: boolean; goods?: Goods; onPick: (id: string) => void };

/** 只收牌号、牌头那句和选中没有：点另一张时只重画新旧两张。 */
const RackTile = memo(function RackTile({ id, tag, was, card, on, dim, goods, onPick }: TileProps) {
  const name = nameOf(card, id), len = wide(name);
  return (
    <li data-at={`shelf:${id}`} className={[on && "on", dim && "dim"].filter(Boolean).join(" ") || undefined}>
      <button type="button" className="rack-card" aria-pressed={on} title={card ? origName(card) : undefined} onClick={() => onPick(id)}>
        <span className={goods ? (card?.modification ? "rack-head art atop" : "rack-head art") : "rack-head"}>
          {goods && <CardArt card={card} />}
          <em>
            {was !== undefined && <s>{was}</s>}
            {tag}
          </em>
          <strong className={len > 7 ? "long" : undefined} style={{ "--len": len } as CSSProperties}>
            {name}
          </strong>
        </span>
        {goods && <Specs card={card} pkg={goods} />}
        <CardText card={card} drop={goods ? BRIEF : undefined} />
      </button>
      {/* 手机上没有右边那块屏幕：选中的牌就地摊开，原图缩在角上。 */}
      {on && <Original card={card} className="rack-corner" />}
    </li>
  );
});

/** 一行最多几张：物品的格子宽些，摆三张；一档特别多时摆四张、往下滚。不满一行的居中。 */
const cols = (n: number, goods: Goods) => Math.min(n, goods && n <= 6 ? 3 : 4);

/** view 是只能看的时候：没有哪张拿得到，也就不压暗。more 只在手机上摆，跟在选中那张的后面。 */
export function CardRack({ list, cards, pick, view, goods, more, onPick }: { list: RackCard[]; cards: Map<string, CardDef>; pick: string | null; view: boolean; goods?: Goods; more?: ReactNode; onPick: (id: string) => void }) {
  return (
    <ul className={["rack", goods && "goods", goods && list.length > 6 && "many"].filter(Boolean).join(" ")} style={{ "--cols": cols(list.length, goods) } as CSSProperties}>
      {list.map((c) => (
        <Fragment key={c.id}>
          <RackTile {...c} card={cards.get(c.id)} on={c.id === pick} dim={!view && !c.open} goods={goods} onPick={onPick} />
          {more && c.id === pick && <li className="rack-more">{more}</li>}
        </Fragment>
      ))}
    </ul>
  );
}

/** 选中的那张：原图和全文。off 是不在架上的（已经有的）：手机上架子里摊不开它，就摆在架子上面。slots 见 Specs。 */
export function BigCard({ id, card, off, goods, slots, children }: { id: string; card: CardDef | undefined; off: boolean; goods?: Goods; slots?: ReactNode; children?: ReactNode }) {
  return (
    <article className={off ? "rack-big off" : "rack-big"}>
      <Original card={card} className="rack-face" />
      <h3>{nameOf(card, id)}</h3>
      {goods && <Specs card={card} pkg={goods} children={slots} />}
      <CardText words card={card} drop={goods ? DRAWN : undefined} />
      {children}
    </article>
  );
}
