import { useMemo, useState } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, CardInstance, ContentPackage, Op, Seat, TableView, Zone } from "../api/types";
import { IconShuffle } from "../ui/icons";

type Run = (op: Op) => Promise<void>;
type Kind = Zone["kind"];
type Shown = Exclude<Kind, "deck">;

/** 自己的牌在各区能做的事。牌库是暗区，不能按单张操作，只能抽和洗。 */
const moves: Record<Shown, { label: string; to: Kind; toTop?: boolean }[]> = {
  hand: [
    { label: "打出", to: "play" },
    { label: "弃掉", to: "discard" },
    { label: "放回牌库顶", to: "deck", toTop: true },
  ],
  play: [
    { label: "弃掉", to: "discard" },
    { label: "收回手牌", to: "hand" },
  ],
  discard: [
    { label: "收回手牌", to: "hand" },
    { label: "放回牌库顶", to: "deck", toTop: true },
  ],
};

/** 座位面板里的卡区：场上、手牌、牌库和弃牌堆。对手的手牌只看到牌背。 */
export function CardArea({ view, pkg, seat, run }: { view: TableView; pkg: ContentPackage; seat: Seat; run: Run }) {
  const defs = useMemo(() => new Map(pkg.cards.map((c) => [c.id, c])), [pkg]);
  const [showDiscard, setShowDiscard] = useState(false);
  const [building, setBuilding] = useState(false);
  const zone = (k: Kind) => view.zones.find((z) => z.owner === seat && z.kind === k);
  const deck = zone("deck");
  const hand = zone("hand");
  const discard = zone("discard");
  const play = zone("play");
  const mine = view.you === seat;

  const move = (c: CardInstance, to: Kind, toTop?: boolean) => {
    const target = zone(to);
    if (!target) return;
    void run({ type: "card.move", cardId: c.id, toZoneId: target.id, faceUp: to === "play" || to === "discard" ? true : undefined, toTop });
  };
  const row = (kind: Shown, z: Zone | undefined) =>
    z && z.cards.length > 0 ? (
      <CardRow
        kind={kind}
        cards={z.cards}
        defs={defs}
        seat={seat}
        mine={mine}
        onMove={move}
        onExhaust={(c) => void run({ type: "card.setExhausted", cardId: c.id, exhausted: !c.exhausted })}
        onRemove={(c) => void run({ type: "card.removeInstance", cardId: c.id })}
      />
    ) : null;

  return (
    <div className="card-zone">
      {row("play", play)}
      {mine
        ? row("hand", hand)
        : hand &&
          hand.count > 0 && (
            <div className="card-backs" title={`手牌 ${hand.count}`}>
              {Array.from({ length: Math.min(hand.count, 7) }, (_, i) => (
                <i key={i} className={`card-back ${seat}`} />
              ))}
              <b>{hand.count}</b>
            </div>
          )}
      <div className="piles">
        {deck && (
          <button
            className="pile"
            title="牌库：点一下抽一张"
            disabled={!mine || deck.count === 0 || !hand}
            onClick={() => hand && void run({ type: "card.draw", fromZoneId: deck.id, toZoneId: hand.id, count: 1 })}
          >
            <i className={`card-back ${seat}`} />
            <b>{deck.count}</b>
          </button>
        )}
        {mine && deck && (
          <button className="icon" title="洗牌" disabled={deck.count < 2} onClick={() => void run({ type: "card.shuffle", zoneId: deck.id })}>
            <IconShuffle size={15} />
          </button>
        )}
        {discard && (
          <button className={showDiscard ? "pile on" : "pile"} title="弃牌堆" disabled={discard.count === 0} onClick={() => setShowDiscard((v) => !v)}>
            <i className="card-face" />
            <b>{discard.count}</b>
          </button>
        )}
        <span className="spacer" />
        {mine && deck && (
          <button className="ghost" onClick={() => setBuilding(true)}>
            组卡组
          </button>
        )}
      </div>
      {showDiscard && row("discard", discard)}
      {building && deck && <DeckBuilder pkg={pkg} seat={seat} deckId={deck.id} run={run} onClose={() => setBuilding(false)} />}
    </div>
  );
}

function CardFace({ def }: { def: CardDef | undefined }) {
  return (
    <>
      {def?.image && <img src={assetUrl(def.image)} alt="" />}
      <span className="mini-cost">{def?.cost ?? "·"}</span>
      <strong>{def?.name ?? "?"}</strong>
      {def?.text && <small>{def.text}</small>}
    </>
  );
}

function CardRow(p: {
  kind: Shown;
  cards: CardInstance[];
  defs: Map<string, CardDef>;
  seat: Seat;
  mine: boolean;
  onMove: (c: CardInstance, to: Kind, toTop?: boolean) => void;
  onExhaust: (c: CardInstance) => void;
  onRemove: (c: CardInstance) => void;
}) {
  const [peek, setPeek] = useState<{ def: CardDef; rect: DOMRect } | null>(null);
  return (
    <>
      <ul className={`card-row ${p.kind}`}>
        {p.cards.map((c) => {
          const def = c.defId ? p.defs.get(c.defId) : undefined;
          return (
            <li
              key={c.id}
              className={c.exhausted ? `mini-card ${p.seat} exhausted` : `mini-card ${p.seat}`}
              onMouseEnter={(e) => def && setPeek({ def, rect: e.currentTarget.getBoundingClientRect() })}
              onMouseLeave={() => setPeek(null)}
            >
              <CardFace def={def} />
              {p.mine && (
                <span className="card-tools">
                  {p.kind === "play" && <button onClick={() => p.onExhaust(c)}>{c.exhausted ? "复位" : "横置"}</button>}
                  {moves[p.kind].map((m) => (
                    <button key={m.label} onClick={() => p.onMove(c, m.to, m.toTop)}>
                      {m.label}
                    </button>
                  ))}
                  {p.kind === "discard" && <button onClick={() => p.onRemove(c)}>移出游戏</button>}
                </span>
              )}
            </li>
          );
        })}
      </ul>
      {peek && <CardPeek def={peek.def} rect={peek.rect} seat={p.seat} />}
    </>
  );
}

/** 悬停时在卡旁边放大显示，玩家导入的卡图上的字才看得清。 */
function CardPeek({ def, rect, seat }: { def: CardDef; rect: DOMRect; seat: Seat }) {
  const w = 220;
  const h = (w * 7) / 5;
  const toRight = rect.left + rect.width / 2 < window.innerWidth / 2;
  const left = toRight ? rect.right + 12 : rect.left - 12 - w;
  const top = Math.max(8, Math.min(rect.top + rect.height / 2 - h / 2, window.innerHeight - h - 8));
  return (
    <div className={`card-peek mini-card ${seat}`} style={{ left, top, width: w }}>
      <CardFace def={def} />
    </div>
  );
}

/** 组卡组：点卡加一张，点右上角减一张，确定后一次放进牌库并洗牌。 */
function DeckBuilder({ pkg, seat, deckId, run, onClose }: { pkg: ContentPackage; seat: Seat; deckId: string; run: Run; onClose: () => void }) {
  const pool = pkg.cards.filter((c) => !c.side || c.side === seat);
  const decks = [...new Set(pool.map((c) => c.deck))];
  const [counts, setCounts] = useState<Record<string, number>>({});
  const [busy, setBusy] = useState(false);
  const total = Object.values(counts).reduce((a, b) => a + b, 0);
  const cost = pool.reduce((sum, c) => sum + (counts[c.id] ?? 0) * (c.cost ?? 0), 0);
  const add = (id: string, d: number) => setCounts((m) => ({ ...m, [id]: Math.max(0, (m[id] ?? 0) + d) }));

  const submit = async () => {
    setBusy(true);
    // 一种卡一次 card.add，全部加完再洗一次。
    for (const [defId, count] of Object.entries(counts)) if (count > 0) await run({ type: "card.add", defId, zoneId: deckId, count });
    await run({ type: "card.shuffle", zoneId: deckId });
    onClose();
  };

  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className={`deck-builder ${seat}`} onClick={(e) => e.stopPropagation()}>
        <div className="db-body">
          {pool.length === 0 && <p className="muted">内容包里没有这一方能用的卡</p>}
          {decks.map((d) => (
            <section key={d}>
              {decks.length > 1 && <h4>{d}</h4>}
              <ul className="db-grid">
                {pool
                  .filter((c) => c.deck === d)
                  .map((c) => {
                    const n = counts[c.id] ?? 0;
                    return (
                      <li key={c.id} className={n ? `mini-card ${seat} picked` : `mini-card ${seat}`} onClick={() => add(c.id, 1)}>
                        <CardFace def={c} />
                        {n > 0 && (
                          <button
                            className="db-count"
                            title="减一张"
                            onClick={(e) => {
                              e.stopPropagation();
                              add(c.id, -1);
                            }}
                          >
                            {n}
                          </button>
                        )}
                      </li>
                    );
                  })}
              </ul>
            </section>
          ))}
        </div>
        <footer>
          <span>
            <b>{total}</b> 张 · 费用 <b>{cost}</b>
          </span>
          <span className="spacer" />
          <button onClick={onClose}>取消</button>
          <button className="primary" disabled={total === 0 || busy} onClick={() => void submit()}>
            放进牌库
          </button>
        </footer>
      </div>
    </div>
  );
}
