import { useMemo, useState } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, CardInstance, ContentPackage, Group, Op, Seat, TableView, Zone } from "../api/types";
import { useArm } from "../campaign/StoryParts";
import { IconShuffle } from "../ui/icons";
import { markerText, origName, zhName } from "./labels";
import { Peek, ZhNote } from "./Peek";

type Run = (op: Op) => Promise<unknown>;

/** 战役补给牌堆（第 12 节）：公共暗区，只显示张数，领取补给箱时由服务器从堆顶抽。 */
export const SUPPLY_DECK = "supply-deck";
export type AgendaAction = "reveal" | "discard";
type OnAgenda = (ownedCardId: string, action: AgendaAction) => void;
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

/** 一方的牌区和牌的基本操作（挪区、横置、移出），卡区和组卡旁的附属牌共用。 */
function cardOps(view: TableView, seat: Seat, run: Run) {
  // 标准区的 ID 是“座位-类型”；英雄区也是这一方的场上区，按 ID 区分开。
  const zone = (k: Kind) => view.zones.find((z) => z.id === `${seat}-${k}`) ?? view.zones.find((z) => z.owner === seat && z.kind === k);
  const move = (c: CardInstance, to: Kind, toTop?: boolean) => {
    const target = zone(to);
    if (!target) return;
    void run({ type: "card.move", cardId: c.id, toZoneId: target.id, faceUp: to === "play" || to === "discard" ? true : undefined, toTop });
  };
  /**
   * 横置走 card.exhaust（服务器拦住重复横置和本任务已用的牌）；forTask 是“本任务用掉”，回合和激活开始都不复位。
   * 复位是手动修正（平时英雄激活、指挥官状态阶段由服务器自动复位），本任务用掉的不给复位。
   */
  const exhaust = (c: CardInstance, forTask?: boolean) =>
    void run(c.exhausted ? { type: "card.setExhausted", cardId: c.id, exhausted: false } : { type: "card.exhaust", cardId: c.id, ...(forTask ? { forTask } : {}) });
  const remove = (c: CardInstance) => void run({ type: "card.removeInstance", cardId: c.id });
  return { zone, move, exhaust, remove };
}

/**
 * 附到部署组上的牌（#288）：服务器只给看得见那一组的座位发 attachedToGroupId。
 * 这种牌从场上区挪到组卡旁边画，操作照旧；字段没了（解除附属、挪走）就回到场上区。
 * 整组都撤离时组卡不画（见座位面板），牌也留在场上区，不至于哪儿都看不到。
 */
const attachedTo = (view: TableView, c: CardInstance) => {
  const g = c.attachedToGroupId ? view.groups.find((x) => x.id === c.attachedToGroupId) : undefined;
  const gone = g && g.figureIds.length > 0 && g.figureIds.every((id) => view.figures.find((f) => f.id === id)?.evacuated);
  return g && !gone ? g.id : null;
};

/**
 * 座位面板里的卡区：场上、手牌、牌库和弃牌堆。对手的手牌只看到牌背。
 * 战役房间里每个英雄还有一个公开区（p2-hero-<英雄ID>，名字就是英雄名），按英雄分开放在团队场上区下面。
 * onAgenda 是战役议程操作（公开、移出），只有战役房间给。
 */
export function CardArea({ view, pkg, seat, run, onAgenda }: { view: TableView; pkg: ContentPackage; seat: Seat; run: Run; onAgenda?: OnAgenda }) {
  const defs = useMemo(() => new Map(pkg.cards.map((c) => [c.id, c])), [pkg]);
  const [showDiscard, setShowDiscard] = useState(false);
  const { zone, move, exhaust, remove } = cardOps(view, seat, run);
  const deck = zone("deck");
  const hand = zone("hand");
  const discard = zone("discard");
  const play = zone("play");
  const heroZones = view.zones.filter((z) => z.owner === seat && z.kind === "play" && z !== play && z.cards.length > 0);
  // 补给牌堆不属于哪一方，补给牌都发给英雄，所以放在英雄方的牌堆旁边。
  const supply = seat === "p2" ? view.zones.find((z) => z.id === SUPPLY_DECK) : undefined;
  const mine = view.you === seat;
  // 有待选时服务器只收选择和撤销（choicePending），牌区只留看，抽牌、洗牌和牌上的按钮先收起。
  const act = mine && !view.action?.choice;
  // 对手手牌里公开过的牌（撤销打出后回到手牌的议程，#310）服务器照给牌面，照公开牌画；其余只画牌背。
  const shownHand = !mine && hand ? hand.cards.filter((c) => c.defId) : [];
  const hiddenHand = hand ? hand.count - shownHand.length : 0;

  const row = (kind: Shown, z: Zone | undefined, hero?: boolean) => {
    // 附在组上的牌画在组卡旁边，场上区不再重复。
    const cards = z?.cards.filter((c) => kind !== "play" || !attachedTo(view, c)) ?? [];
    return z && cards.length > 0 ? (
      <CardRow
        kind={kind}
        cards={cards}
        defs={defs}
        seat={seat}
        mine={act}
        hero={hero}
        onMove={move}
        onExhaust={exhaust}
        onRemove={remove}
        onAgenda={onAgenda}
        disabled={z.disabled}
      />
    ) : null;
  };

  return (
    <div className="card-zone">
      {row("play", play)}
      {heroZones.map((z) => (
        <div key={z.id} className={z.disabled ? "card-hero disabled" : "card-hero"} title={z.disabled ? "英雄已退出任务，个人牌保留但不能用" : undefined}>
          <h5>{z.name}</h5>
          {row("play", z, true)}
        </div>
      ))}
      {mine ? (
        row("hand", hand)
      ) : (
        <>
          {row("hand", hand && { ...hand, cards: shownHand })}
          {hiddenHand > 0 && (
            <div className="card-backs" title={`对方手牌 ${hiddenHand} 张没公开`}>
              {Array.from({ length: Math.min(hiddenHand, 7) }, (_, i) => (
                <i key={i} className={`card-back ${seat}`} />
              ))}
              <b>{hiddenHand}</b>
            </div>
          )}
        </>
      )}
      <div className="piles">
        {supply && (
          <span className="pile supply-pile" title={`补给牌堆还剩 ${supply.count} 张，英雄领取补给箱时从这里抽`}>
            <i className="card-back supply" />
            <b>{supply.count}</b>
          </span>
        )}
        {deck && (
          <button
            className="pile"
            title={mine ? `牌库还剩 ${deck.count} 张，点一下抽一张` : `牌库还剩 ${deck.count} 张`}
            disabled={!act || deck.count === 0 || !hand}
            onClick={() => hand && void run({ type: "card.draw", fromZoneId: deck.id, toZoneId: hand.id, count: 1 })}
          >
            <i className={`card-back ${seat}`} />
            <b>{deck.count}</b>
          </button>
        )}
        {mine && deck && (
          <button className="icon" title="洗牌库" disabled={!act || deck.count < 2} onClick={() => void run({ type: "card.shuffle", zoneId: deck.id })}>
            <IconShuffle size={15} />
          </button>
        )}
        {discard && (
          <button className={showDiscard ? "pile on" : "pile"} title={`弃牌堆 ${discard.count} 张，点一下${showDiscard ? "收起" : "翻看"}`} disabled={discard.count === 0} onClick={() => setShowDiscard((v) => !v)}>
            <i className="card-face" />
            <b>{discard.count}</b>
          </button>
        )}
      </div>
      {showDiscard && row("discard", discard)}
    </div>
  );
}

/** 组卡旁边的附属牌：紧挨着组卡，操作和场上牌一样；没有附属牌就什么都不画。 */
export function AttachedCards({ view, pkg, group, run }: { view: TableView; pkg: ContentPackage; group: Group; run: Run }) {
  const defs = useMemo(() => new Map(pkg.cards.map((c) => [c.id, c])), [pkg]);
  // 附属牌在持有方的场上区，都有座位。
  const zones = view.zones.filter((z) => z.owner && z.kind === "play" && z.cards.some((c) => attachedTo(view, c) === group.id));
  if (zones.length === 0) return null;
  return (
    <li className="unit-attach">
      {zones.map((z) => {
        const seat = z.owner!;
        const { move, exhaust, remove } = cardOps(view, seat, run);
        return (
          <CardRow
            key={z.id}
            kind="play"
            cards={z.cards.filter((c) => attachedTo(view, c) === group.id)}
            defs={defs}
            seat={seat}
            mine={view.you === seat && !view.action?.choice}
            onMove={move}
            onExhaust={exhaust}
            onRemove={remove}
            disabled={z.disabled}
          />
        );
      })}
    </li>
  );
}

export function CardFace({ def }: { def: CardDef | undefined }) {
  return (
    <>
      {def?.image && <img src={assetUrl(def.image)} alt="" loading="lazy" />}
      <span className="mini-cost">{def?.cost ?? "·"}</span>
      <strong title={origName(def)}>{def ? zhName(def) : "?"}</strong>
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
  /** 英雄的个人牌区：多给一个“本任务用掉”。 */
  hero?: boolean;
  onMove: (c: CardInstance, to: Kind, toTop?: boolean) => void;
  onExhaust: (c: CardInstance, forTask?: boolean) => void;
  onRemove: (c: CardInstance) => void;
  onAgenda?: OnAgenda;
  /** 整个区停用（英雄退出任务）：牌照常显示、能悬停看，不给操作。 */
  disabled?: boolean;
}) {
  const [peek, setPeek] = useState<{ def: CardDef; rect: DOMRect; manual: boolean } | null>(null);
  const { armed, press } = useArm();
  /**
   * 按战役持有牌摆上的议程。没翻开的是秘密议程，给“公开”；翻开的给“移出”（从存档里去掉）。
   * 按牌面朝向分，不按区：撤销打出后议程回到手牌但保持公开（#310），这时服务器只认“移出”。
   * 议程不给普通的打出、弃掉和收回。
   */
  const agendaTools = (c: CardInstance, id: string) =>
    !c.faceUp ? (
      <button title="公开后撤销这一步，牌也会保持公开" onClick={() => press(`reveal:${c.id}`, () => p.onAgenda!(id, "reveal"))}>
        {armed === `reveal:${c.id}` ? "确认公开" : "公开"}
      </button>
    ) : (
      <>
        {p.kind === "play" && !c.exhaustedForTask && (
          <button title={c.exhausted ? "转回竖着，表示又能用了" : "横过来，表示这一轮用过了"} onClick={() => p.onExhaust(c)}>
            {c.exhausted ? "复位" : "横置"}
          </button>
        )}
        <button title="从战役存档里去掉这张议程" onClick={() => press(`discard:${c.id}`, () => p.onAgenda!(id, "discard"))}>
          {armed === `discard:${c.id}` ? "确认移出" : "移出"}
        </button>
      </>
    );
  return (
    <>
      <ul className={`card-row ${p.kind}`}>
        {p.cards.map((c) => {
          const def = c.defId ? p.defs.get(c.defId) : undefined;
          const agenda = p.onAgenda && c.ownedCardId && def?.preparation?.agendaKind ? c.ownedCardId : null;
          const off = p.disabled || c.disabled;
          // 补给牌的效果由玩家按牌面自己处理（服务器标 fallback: "manual"；旧服务器没这个字段，补给牌一律算）。
          const manual = c.fallback === "manual" || Boolean(c.supply);
          // 横置（这一轮用过，激活开始时自动复位）和本任务用掉（到任务结束都不能再用）分开画。
          const spent = Boolean(c.exhaustedForTask);
          return (
            <li
              key={c.id}
              className={["mini-card", p.seat, c.exhausted && !spent && "exhausted", spent && "spent", c.supply && "supply", agenda && !c.faceUp && "secret", off && "disabled"].filter(Boolean).join(" ")}
              onMouseEnter={(e) => def && setPeek({ def, rect: e.currentTarget.getBoundingClientRect(), manual })}
              onMouseLeave={() => setPeek(null)}
            >
              <CardFace def={def} />
              {/* 牌上的标记（#276）：底部一行，名字和数量照服务器给的写。 */}
              {c.markers?.length ? (
                <span className="card-markers">
                  {c.markers.map((m) => (
                    <i key={m.id} title={markerText(m)}>
                      {m.label}
                      <b>{m.count}</b>
                    </i>
                  ))}
                </span>
              ) : null}
              {spent ? (
                <i className="card-stamp">本任务已用</i>
              ) : (
                manual && (
                  <i className="card-flag" title="效果按牌面自己处理">
                    手动
                  </i>
                )
              )}
              {p.mine && !off && (
                <span className="card-tools">
                  {agenda ? (
                    agendaTools(c, agenda)
                  ) : (
                    <>
                      {p.kind === "play" && !spent && (
                        <button title={c.exhausted ? "转回竖着，表示又能用了" : "横过来，表示这一轮用过了"} onClick={() => p.onExhaust(c)}>
                          {c.exhausted ? "复位" : "横置"}
                        </button>
                      )}
                      {p.hero && !spent && !c.exhausted && (
                        <button title="用掉以后到这次任务结束都不能再用" onClick={() => p.onExhaust(c, true)}>
                          本任务用掉
                        </button>
                      )}
                      {/* 补给牌只能自己用：不给收回手牌，弃掉或移出游戏都行。 */}
                      {moves[p.kind]
                        .filter((m) => !c.supply || m.to === "discard")
                        .map((m) => (
                          <button key={m.label} onClick={() => p.onMove(c, m.to, m.toTop)}>
                            {m.label}
                          </button>
                        ))}
                      {(p.kind === "discard" || (c.supply && p.kind === "play")) && (
                        <button title="这一局不再用这张牌" onClick={() => p.onRemove(c)}>
                          移出游戏
                        </button>
                      )}
                    </>
                  )}
                </span>
              )}
            </li>
          );
        })}
      </ul>
      {peek && <CardPeek def={peek.def} rect={peek.rect} seat={p.seat} manual={peek.manual} />}
    </>
  );
}

/** 悬停时在卡旁边放大显示，玩家导入的卡图上的字才看得清；有中文就在卡下面附上译文。 */
export function CardPeek({ def, rect, seat, manual }: { def: CardDef; rect: DOMRect; seat: Seat; manual?: boolean }) {
  return (
    <Peek rect={rect} width={220}>
      <div className={`card-peek mini-card ${seat}`}>
        <CardFace def={def} />
      </div>
      <ZhNote name={def.name} nameZh={def.nameZh} text={def.textZh} />
      {manual && <p className="peek-manual">平台不替这张牌结算，用的时候按牌面自己处理。</p>}
    </Peek>
  );
}
