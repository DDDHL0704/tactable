import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Seat, TableView, UnitDef } from "../api/types";
import { CardFace } from "./CardArea";
import { instant, type Follower } from "./follow";
import { sayFigure, zhName } from "./labels";
import { ZhNote, ZoomArt } from "./Peek";
import { flipOf } from "./play";
import { cratesIn, useCrate, type Crate } from "./supply";
import { cardImage } from "./UnitStats";

/** 不是自己开的箱，看几秒自己收；亮出来的牌多，多留一会。后面又开了一箱，这一箱至少留 NEXT。 */
const LINGER = 4500;
const LINGER_SHOWN = 8000;
const NEXT = 320;

/** 该摆出来的那一箱，和它几时翻。断线时错过的不补；撤销了，战报里没了，牌也就收了。 */
export function useOpened(view: TableView, follow: Follower | null) {
  const [crate, close] = useCrate(view);
  const missed = useRef<{ from: TableView | null; keys: Set<string> }>({ from: null, keys: new Set() }).current;
  if (follow?.landed && missed.from !== follow.landed) {
    missed.from = follow.landed;
    for (const c of cratesIn(follow.landed.log)) missed.keys.add(c.key);
  }
  const late = crate !== null && missed.keys.has(crate.key);
  useEffect(() => {
    if (late) close();
  }, [crate?.key, late]);
  return {
    crate: late ? null : crate,
    flip: crate && !instant() ? flipOf(follow?.play, crate.cardId) : null,
    more: crate !== null && cratesIn(view.log).at(-1)!.key !== crate.key,
    close,
  };
}

/**
 * 开箱：牌在地图边上翻过来，旁边写清进了手里还是当场用掉；让对方亮部署牌的，把亮出来的一并排开。
 * 不挡操作：两席各看各的，翻完就能接着点。开箱的一席留到自己做下一步，另一席几秒后自己收。
 */
export function CrateReveal({ crate, view, pkg, units, seatName, flip = null, more, hold, onDone }: {
  crate: Crate;
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  seatName: (s: Seat) => string;
  /** 从哪一刻起翻、翻多久；已经过点了就直接摆着。 */
  flip?: { at: number; ms: number } | null;
  /** 后面又开了一箱，等着换上来。 */
  more?: boolean;
  /** 剧情盖着时先不收。 */
  hold?: boolean;
  onDone: () => void;
}) {
  const mine = view.you !== null && crate.seat === view.you;
  const card = pkg.cards.find((c) => c.id === crate.cardId);
  const figure = view.figures.find((f) => f.id === crate.figureId);
  const hero = figure ? sayFigure(figure, units, view) : crate.seat ? seatName(crate.seat) : "";
  const shown = crate.revealed;
  const [turn] = useState(() => {
    const now = performance.now();
    return flip && flip.at + flip.ms > now ? { born: now, wait: Math.round(flip.at - now), ms: flip.ms, from: flip.at } : { born: now, wait: 0, ms: 0, from: now };
  });
  // 动画默认从画出第一帧起算，机器一卡就比放行晚：钉在同一个时刻上，卡过去了就直接是翻完的样子，不会键亮了牌还在翻。
  const box = useRef<HTMLElement>(null);
  useLayoutEffect(() => {
    for (const a of box.current?.getAnimations({ subtree: true }) ?? []) a.startTime = turn.born;
  }, []);
  const done = useRef(onDone);
  done.current = onDone;
  const linger = more ? NEXT : mine ? null : shown ? LINGER_SHOWN : LINGER;
  useEffect(() => {
    if (linger === null || hold) return;
    const t = window.setTimeout(() => done.current(), Math.max(0, turn.from + turn.ms + linger - performance.now()));
    return () => window.clearTimeout(t);
  }, [linger, hold]);
  // 亮的是指挥官方手里的牌：自己是那一方，就说成被看到了。
  const foe: Seat = crate.seat === "p1" ? "p2" : "p1";
  const whose = foe === view.you ? "你" : seatName(foe);
  // 停在开箱那枚的对面，不压着它；手机上横不开，分上下。
  const far = figure && figure.x !== null && figure.y !== null ? [figure.x * 2 + figure.w > view.map.width ? "at-left" : "at-right", figure.y * 2 + figure.h > view.map.height ? "at-top" : "at-low"] : ["at-right", "at-top"];
  return (
    <section
      ref={box}
      className={["crate-reveal", shown && "wide", !turn.ms && "still", ...far].filter(Boolean).join(" ")}
      style={{ "--wait": `${turn.wait}ms`, "--flip": `${turn.ms}ms` } as CSSProperties}
      role="status"
      aria-label={`${hero}开箱`}
      data-cover
    >
      <div className="crate-got">
        <div className={`crate-card card-peek mini-card ${crate.seat ?? ""}`}>
          <CardFace def={card} />
        </div>
        <p className={crate.used ? "used" : undefined}>
          {hero}
          {crate.used ? "当场用掉" : "收进手里"}
        </p>
        {card?.image && <ZhNote name={card.name} nameZh={card.nameZh} text={card.textZh} />}
      </div>
      {shown && (
        <div className="crate-shown">
          <h3>{shown.length ? `${whose}手里的部署牌` : `${whose}手里一张部署牌也没有`}</h3>
          {shown.length > 0 && (
            <ul>
              {shown.map((id, i) => {
                const unit = units.get(id);
                const art = unit && cardImage(unit, pkg);
                return (
                  <li key={i}>
                    {art ? <ZoomArt src={art} seat={foe} className="crate-unit" /> : <span className={`crate-unit unit-art ${foe}`}>{unit?.image ? <img src={assetUrl(unit.image)} alt="" /> : <span>{unit ? zhName(unit).slice(0, 1) : "?"}</span>}</span>}
                    <span>{unit ? zhName(unit) : "?"}</span>
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      )}
      <button className="crate-shut" aria-label="收起" onClick={onDone}>
        ×
      </button>
    </section>
  );
}

/** 点物资箱的数字：每一箱是谁开的、开出了什么，最下面是还有几箱、结算时换多少钱。 */
export function CrateList({ opened, count, each, view, pkg, units, onClose }: {
  opened: { heroId: string; cardId: string; used?: boolean }[];
  /** 手上还有几箱。比记录多，就是服务器开始记之前还开过；花掉几箱不知道，所以少了几条说不准，不写数。 */
  count: number;
  each: number | null;
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  onClose: () => void;
}) {
  const heroOf = (heroId: string) => {
    const unit = units.get(view.groups.find((g) => g.heroId === heroId)?.unitDefId ?? heroId);
    return unit ? zhName(unit) : "?";
  };
  const [first] = useState(() => performance.now());
  return (
    <div className="modal-backdrop crate-back" onClick={() => performance.now() - first > 200 && onClose()} onKeyDown={(e) => e.key === "Escape" && onClose()}>
      <section className="crate-list" role="dialog" aria-label="开过的物资箱" onClick={(e) => e.stopPropagation()}>
        {count > opened.length && <p className="crate-lost">更早开的没有记录</p>}
        <ol>
          {opened.map((o, i) => {
            const card = pkg.cards.find((c) => c.id === o.cardId);
            return (
              <li key={i}>
                {card?.image ? <ZoomArt src={card.image} className="crate-thumb" /> : <span className="crate-thumb" />}
                <strong>{card ? zhName(card) : "?"}</strong>
                <span>
                  {heroOf(o.heroId)}
                  {o.used && "，当场用掉"}
                </span>
              </li>
            );
          })}
        </ol>
        <footer>
          <span>
            {count ? (
              <>
                还有 <b>{count}</b> 箱{each !== null && <>，结算时每箱 <b>{each}</b> 信用点</>}
              </>
            ) : (
              "箱子都花掉了"
            )}
          </span>
          <button autoFocus onClick={onClose}>
            关闭
          </button>
        </footer>
      </section>
    </div>
  );
}
