import { useEffect, useRef, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Seat, TableView, UnitDef } from "../api/types";
import { CardFace } from "./CardArea";
import { sayFigure, zhName } from "./labels";
import { ZhNote, ZoomArt } from "./Peek";
import type { Crate } from "./supply";
import { cardImage } from "./UnitStats";

/** 不是自己开的箱，看几秒自己收；亮出来的牌多，多留一会。 */
const LINGER = 4500;
const LINGER_SHOWN = 8000;

/**
 * 开箱：牌在画面中间翻过来，下面写清进了手里还是当场用掉；让对方亮部署牌的，把亮出来的一并排开。
 * 开箱的一席点了才收，另一席也看得到，几秒后自己收。
 */
export function CrateReveal({ crate, view, pkg, units, seatName, hold, onDone }: {
  crate: Crate;
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  seatName: (s: Seat) => string;
  /** 给样例页截图用：不自己收。 */
  hold?: boolean;
  onDone: () => void;
}) {
  const mine = view.you !== null && crate.seat === view.you;
  const card = pkg.cards.find((c) => c.id === crate.cardId);
  const figure = view.figures.find((f) => f.id === crate.figureId);
  const hero = figure ? sayFigure(figure, units, view) : crate.seat ? seatName(crate.seat) : "";
  const shown = crate.revealed;
  const opened = useRef(performance.now());
  // 点箱子的第二下、上一箱的那一下不算。
  const close = () => performance.now() - opened.current > 350 && onDone();
  const done = useRef(onDone);
  done.current = onDone;
  useEffect(() => {
    if (mine || hold) return;
    const t = window.setTimeout(() => done.current(), shown ? LINGER_SHOWN : LINGER);
    return () => window.clearTimeout(t);
  }, [mine, hold, shown]);
  // 亮的是指挥官方手里的牌：自己是那一方，就说成被看到了。
  const foe: Seat = crate.seat === "p1" ? "p2" : "p1";
  const whose = foe === view.you ? "你" : seatName(foe);
  return (
    <div className="modal-backdrop crate-back" onClick={mine ? undefined : close} onKeyDown={(e) => e.key === "Escape" && close()}>
      <section className={shown ? "crate-reveal wide" : "crate-reveal"} role="dialog" aria-label={`${hero}开箱`}>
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
                    <li key={i} style={{ animationDelay: `${0.45 + i * 0.09}s` }}>
                      {art ? <ZoomArt src={art} seat={foe} className="crate-unit" /> : <span className={`crate-unit unit-art ${foe}`}>{unit?.image ? <img src={assetUrl(unit.image)} alt="" /> : <span>{unit ? zhName(unit).slice(0, 1) : "?"}</span>}</span>}
                      <span>{unit ? zhName(unit) : "?"}</span>
                    </li>
                  );
                })}
              </ul>
            )}
          </div>
        )}
        {mine && (
          <button className="primary" autoFocus onClick={close}>
            {crate.used ? "继续" : "收下"}
          </button>
        )}
      </section>
    </div>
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
