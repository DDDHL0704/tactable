import { useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, CardInstance, ContentPackage, Group, Op, Seat, TableView, UnitDef, Zone } from "../api/types";
import { useArm, useEsc } from "../campaign/StoryParts";
import { IconShuffle } from "../ui/icons";
import { figureName, markerText, origName, zhName } from "./labels";
import { Peek, ZhNote } from "./Peek";
import { rosterStage } from "./roster";
import { weaponOf } from "./weapons";

type Run = (op: Op) => Promise<unknown>;

/** 战役补给牌堆（第 12 节）：公共暗区，只显示张数，领取补给箱时由服务器从堆顶抽。 */
export const SUPPLY_DECK = "supply-deck";
export type AgendaAction = "reveal" | "discard";
type OnAgenda = (ownedCardId: string, action: AgendaAction) => void;
/** 遭遇战打出指令牌（#901）：一条是一张牌，有使用条件的带上用它的棋子。 */
type CommandPlay = { cardId: string; figureId?: string };
/**
 * 遭遇战手里的指令牌走 card.playCommands：服务器公开、结算、再弃掉，前端不挪牌。
 * 同一时点要打几张时先排进 queue，按排的顺序一起交；同名的不能排两张。
 * users 是这张牌能由谁打出：没有使用条件是 null；有条件时是本方在场、没失能、各项条件都对得上的棋子。
 * answerOnly 的牌只能等服务器询问时用（见 answerOnly），手牌上不给打出。
 * cards 是能打的全部牌：手牌加本轮借来的（#1034），排队查同名、写牌名都按它找。
 */
type Commands = {
  queue: CommandPlay[];
  setQueue: (q: CommandPlay[]) => void;
  cards: CardInstance[];
  users: (def: CardDef) => { id: string; name: string }[] | null;
  answerOnly: (def: CardDef) => boolean;
  play: (plays: CommandPlay[]) => void;
};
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

/**
 * 一方的牌区和牌的基本操作（挪区、横置、移出），卡区和组卡旁的附属牌共用。
 */
function cardOps(view: TableView, seat: Seat, run: Run) {
  // 标准区的 ID 是“座位-类型”；英雄区也是这一方的场上区，按 ID 区分开。
  const zone = (k: Kind) => view.zones.find((z) => z.id === `${seat}-${k}`) ?? view.zones.find((z) => z.owner === seat && z.kind === k);
  const move = (c: CardInstance, to: Kind, toTop?: boolean) => {
    // 英雄的个人牌打出时回这个英雄的公开区：服务器只在英雄激活时复位自己区里的牌，落到团队区就不再复位（审计 TAU-051）。
    // 看得见的牌带所属英雄 heroId（#657），刷新后从弃牌堆、手牌打出也认得；这名英雄的区没了（比如退出任务）就落到团队区。
    const home = to === "play" && c.heroId ? `${seat}-hero-${c.heroId}` : undefined;
    const heroZone = home ? view.zones.find((z) => z.id === home) : undefined;
    const target = heroZone ?? zone(to);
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
  // 组军期也只看：指令牌、升级牌按整份方案换，抽到手上确认不了。
  const roster = rosterStage(view) !== null;
  const act = mine && !view.action?.choice && !roster;
  const units = useMemo(() => new Map(pkg.units.map((u) => [u.id, u])), [pkg]);
  // 带临时特性的状态（#999）：状态编号到它给的特性。
  const granted = useMemo(() => new Map(pkg.conditions.flatMap((c) => (c.grantedTags?.length ? [[c.id, c.grantedTags] as const] : []))), [pkg]);
  // 附属升级牌给整组的特性（#1058）：本方场上区正面朝上、没停用、附在某组上的牌，横置也算。按组实例记，同名的两组互不沾。
  const groupTags = useMemo(() => {
    const m = new Map<string, string[]>();
    for (const c of play && !play.disabled ? play.cards : []) {
      const tags = c.attachedToGroupId && c.faceUp && !c.disabled && c.defId ? defs.get(c.defId)?.skirmishUpgrade?.attachment?.grantedTags : undefined;
      if (tags?.length) m.set(c.attachedToGroupId!, [...(m.get(c.attachedToGroupId!) ?? []), ...tags]);
    }
    return m;
  }, [play, defs]);
  const { responders, actionCosts } = useMemo(() => commandEffects(pkg.effects ?? []), [pkg]);
  /**
   * 本轮借来的指令牌（#1034）：服务器在本方手牌区给编号，牌还在对手的公开弃牌区里，按编号去那儿找。
   * 只能打出（照旧 card.playCommands），不算手牌数，也不给弃掉、放回这些手牌操作；牌离开那个弃牌区就不再列出。
   */
  const other: Seat = seat === "p1" ? "p2" : "p1";
  const lent = view.zones.find((z) => z.id === `${other}-discard`);
  const borrowed = mine && hand?.borrowedCommandIds?.length ? hand.borrowedCommandIds.flatMap((id) => lent?.cards.find((c) => c.id === id) ?? []) : [];
  const playable = borrowed.length ? [...(hand?.cards ?? []), ...borrowed] : (hand?.cards ?? []);
  const [queue, setQueue] = useState<CommandPlay[]>([]);
  // 排着的牌离开了手牌或借用（打出去了、弃掉了、撤销、换轮）就从队里拿掉。
  const handIds = playable.map((c) => c.id).join(",");
  useEffect(() => {
    setQueue((q) => (q.every((x) => handIds.split(",").includes(x.cardId)) ? q : q.filter((x) => handIds.split(",").includes(x.cardId))));
  }, [handIds]);
  const commands: Commands | undefined =
    view.mode === "skirmish" && mine
      ? {
          queue,
          setQueue,
          cards: playable,
          users: (def) => (def.commandUser ? commandUsers(view, seat, units, granted, groupTags, def.commandUser, actionCosts.get(def.id) ?? 0) : null),
          answerOnly: (def) => answerOnly(def, responders),
          play: (plays) => void run({ type: "card.playCommands", plays }),
        }
      : undefined;
  // 对手手牌里公开过的牌（撤销打出后回到手牌的议程，#310）服务器照给牌面，照公开牌画；其余只画牌背。
  const shownHand = !mine && hand ? hand.cards.filter((c) => c.defId) : [];
  const hiddenHand = hand ? hand.count - shownHand.length : 0;

  // 自己牌区新来的牌（抽到的、领到的补给、刚挪过来的）在看得见的范围外时横着滚过去，整张看得见就不动（审计 TAU-056）。
  // 按“区/牌”记见过的位置：空区第一次来牌、牌从一个区挪到另一个区都算新来；第一次画不算，有待选时不抢位置，对方的牌区不动。
  const zoneRef = useRef<HTMLDivElement>(null);
  const seen = useRef<Set<string> | null>(null);
  const ids = view.zones.filter((z) => z.owner === seat).flatMap((z) => z.cards.map((c) => `${z.id}/${c.id}`));
  const idKey = ids.join(",");
  useLayoutEffect(() => {
    const fresh = seen.current && act ? ids.filter((id) => !seen.current!.has(id)) : [];
    seen.current = new Set(ids);
    const last = fresh[fresh.length - 1]?.split("/").pop();
    const el = last && zoneRef.current?.querySelector<HTMLElement>(`[data-card="${last}"]`);
    if (el) revealX(el);
    // ids 由 idKey 代表：牌的集合变了才重算。
  }, [idKey, act]);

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
        commands={kind === "hand" ? commands : undefined}
        disabled={z.disabled}
      />
    ) : null;
  };

  // 牌堆、弃牌堆固定在牌区最左边，手牌多了只在手牌那一格里横着滚，抽牌按钮不跟着往右挪（审计第 16 条）。
  // 战役里一条要摆四名英雄，牌堆挪到部署卡下面那行空处，右边整块留给牌，不然自己的牌只露得出一条边。
  const under = view.mode === "campaign";
  const piles = (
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
          title={mine && !roster ? `牌库还剩 ${deck.count} 张，点一下抽一张` : `牌库还剩 ${deck.count} 张`}
          disabled={!act || deck.count === 0 || !hand}
          onClick={() => hand && void run({ type: "card.draw", fromZoneId: deck.id, toZoneId: hand.id, count: 1 })}
        >
          <i className={`card-back ${seat}`} />
          <b>{deck.count}</b>
        </button>
      )}
      {mine && deck && !roster && (
        <button className="icon" title="洗牌库" disabled={!act || deck.count < 2} onClick={() => void run({ type: "card.shuffle", zoneId: deck.id })}>
          <IconShuffle size={15} />
        </button>
      )}
      {discard && !roster && (
        <button className={showDiscard ? "pile on" : "pile"} title={`弃牌堆 ${discard.count} 张，点一下${showDiscard ? "收起" : "翻看"}`} disabled={discard.count === 0} onClick={() => setShowDiscard((v) => !v)}>
          <i className="card-face" />
          <b>{discard.count}</b>
        </button>
      )}
    </div>
  );
  return (
    <>
      {under && piles}
      <div ref={zoneRef} className="card-zone">
        {!under && piles}
        {showDiscard && row("discard", discard)}
        {mine ? (
          <>
            {act && queue.length > 0 && <CommandQueue queue={queue} cards={playable} defs={defs} view={view} units={units} onPlay={() => commands?.play(queue)} onClear={() => setQueue([])} />}
            {row("hand", hand)}
            {/* 借来的牌紧跟手牌，用对手的颜色画，和自己的手牌分开。 */}
            {borrowed.length > 0 && (
              <CardRow kind="hand" borrowed cards={borrowed} defs={defs} seat={other} mine={act} onMove={move} onExhaust={exhaust} onRemove={remove} commands={commands} />
            )}
          </>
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
        {row("play", play)}
        {heroZones.map((z) => (
          <div key={z.id} className={z.disabled ? "card-hero disabled" : "card-hero"} title={z.disabled ? "英雄已退出任务，个人牌保留但不能用" : undefined}>
            <h5>{z.name}</h5>
            {row("play", z, true)}
          </div>
        ))}
      </div>
    </>
  );
}

/**
 * 把牌横着滚进看得见的地方：只动横向滚动的祖先（手牌格、座位条），不动整页和地图，整张已经看得见就不动。
 * 立即滚，不用平滑：里外两层要按里层滚完后的位置再算外层。
 */
function revealX(el: HTMLElement) {
  for (let box = el.parentElement; box; box = box.parentElement) {
    const ox = getComputedStyle(box).overflowX;
    if ((ox !== "auto" && ox !== "scroll") || box.scrollWidth <= box.clientWidth) continue;
    const r = el.getBoundingClientRect();
    const b = box.getBoundingClientRect();
    if (r.left < b.left) box.scrollLeft -= b.left - r.left + 8;
    else if (r.right > b.right) box.scrollLeft += r.right - b.right + 8;
  }
}

/**
 * 能用这张指令牌的本方棋子（#901、#981、#987）：在场、没失能、没退出，名字、阵营、全部标签、任选标签、大小和独特都对得上。
 * 标签是单位卡上的，加上身上状态给的临时特性（#999）和所在组附属升级牌给的特性（#1058）。要求在激活中的，只认本方正在激活的那枚（#1000）；
 * 打出要付行动的（actions > 0）也只认它，且剩下的行动要够（服务器按同样的条件收）。
 * 和终端或敌人相邻、看得到敌我棋子要按地图和视线算，这里不筛，由服务器在公开前核对；其余条件服务器也会再查一次。
 */
function commandUsers(
  view: TableView,
  seat: Seat,
  units: Map<string, UnitDef>,
  granted: Map<string, readonly string[]>,
  groupTags: Map<string, readonly string[]>,
  user: NonNullable<CardDef["commandUser"]>,
  actions: number,
) {
  const a = view.activation;
  return view.figures
    .filter((f) => {
      const u = units.get(f.unitDefId);
      if (f.owner !== seat || f.defeated || f.x === null || f.flags.withdrawn || f.flags.incapacitated || !u) return false;
      const one = f.w === 1 && f.h === 1;
      const tags = new Set([...(u.tags ?? []), ...f.conditions.flatMap((c) => granted.get(c) ?? []), ...(groupTags.get(f.groupId) ?? [])]);
      return (
        (!user.unitName || user.unitName === u.name) &&
        (!user.faction || user.faction === u.faction) &&
        (!(user.duringActivation || actions > 0) || (a?.seat === seat && a.figureId === f.id && a.actionsLeft >= actions)) &&
        (user.tags ?? []).every((t) => tags.has(t)) &&
        (!user.tagsAny || user.tagsAny.some((t) => tags.has(t))) &&
        (!user.small || one) &&
        (!user.large || !one) &&
        (!user.massive || Boolean(u.massive)) &&
        (!user.unique || Boolean(u.unique))
      );
    })
    .map((f) => ({ id: f.id, name: figureName(f, units) }));
}

/**
 * 从效果定义里挑出指令牌的两类信息：
 * responders 是只能响应的牌编号：攻防、掷骰时的，还有本方部署组全灭时的（#1022）。只看 commandResponse，不管牌有没有 commandUser。
 * 同一编号另有 commandAction 行动用法的（#1004）不算，手牌上照样能打出。
 * actionCosts 是打出时（card.commandPlay）要付的行动数，和服务器一样把同一张牌的几条效果加起来。
 */
function commandEffects(effects: NonNullable<ContentPackage["effects"]>) {
  const respond = new Set<string>();
  const asAction = new Set<string>();
  const actionCosts = new Map<string, number>();
  for (const e of effects) {
    const ref = e.source.ref;
    if (e.source.commandResponse) respond.add(ref);
    if (e.source.commandAction) asAction.add(ref);
    if (e.source.kind === "card" && e.timing?.includes("card.commandPlay")) {
      const n = (e.cost?.actions ?? 0) + (e.cost?.type === "action" ? (e.cost.amount ?? 0) : 0);
      if (n > 0) actionCosts.set(ref, (actionCosts.get(ref) ?? 0) + n);
    }
  }
  return { responders: new Set([...respond].filter((r) => !asAction.has(r))), actionCosts };
}

/**
 * 只能等服务器询问再用的指令牌（#992、#995、#996、#1022）：轮初或状态阶段的牌、取消牌、各种响应牌。
 * 服务器不收这些牌的主动打出，手牌上不摆“打出”，到了时点会私下弹待选。
 * 复制牌（#1048）自己不带效果、时点和取消，不算在内：手牌上照旧能打出，复制到响应类的牌时由服务器在原时点询问。
 */
function answerOnly(def: CardDef, responders: Set<string>) {
  return Boolean(def.commandWindow || def.commandCancel || responders.has(def.id));
}

/** 同一时点排好的指令牌：按顺序列出，一起打出或清空。 */
function CommandQueue(p: { queue: CommandPlay[]; cards: CardInstance[]; defs: Map<string, CardDef>; view: TableView; units: Map<string, UnitDef>; onPlay: () => void; onClear: () => void }) {
  const cardName = (id: string) => {
    const def = p.defs.get(p.cards.find((c) => c.id === id)?.defId ?? "");
    return def ? zhName(def) : "?";
  };
  return (
    <div className="command-queue">
      <ol>
        {p.queue.map((q) => (
          <li key={q.cardId}>
            {cardName(q.cardId)}
            {q.figureId && <small>{figureName(p.view.figures.find((f) => f.id === q.figureId), p.units)}</small>}
          </li>
        ))}
      </ol>
      <div>
        <button className="primary" onClick={p.onPlay}>
          打出 {p.queue.length} 张
        </button>
        <button onClick={p.onClear}>清空</button>
      </div>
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
            mine={view.you === seat && !view.action?.choice && !rosterStage(view)}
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
  // 没图时露出来的牌面文字：先用中文，没有才用原文。
  const text = def?.textZh?.trim() || def?.text;
  return (
    <>
      {def?.image && <img src={assetUrl(def.image)} alt="" loading="lazy" />}
      <span className="mini-cost">{def?.cost ?? "·"}</span>
      <strong title={origName(def)}>{def ? zhName(def) : "?"}</strong>
      {text && <small>{text}</small>}
    </>
  );
}

/** 补给牌的效果由玩家按牌面自己处理（服务器标 fallback: "manual"；旧服务器没这个字段，补给牌一律算）。 */
const isManual = (c: CardInstance) => c.fallback === "manual" || Boolean(c.supply);

/** 一排小卡：悬停放大，点开大图；mine 为假时没有按钮，只能看（英雄详情里看公开牌也用它）。 */
export function CardRow(p: {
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
  /** 遭遇战自己的手牌：指令牌改走打出操作（#901）。 */
  commands?: Commands;
  /** 本轮借来的对手指令牌（#1034）：只给打出，没有弃掉、放回这些手牌操作。 */
  borrowed?: boolean;
  /** 整个区停用（英雄退出任务）：牌照常显示、能悬停看，不给操作。 */
  disabled?: boolean;
}) {
  // 鼠标指着的牌：旁边放大，小卡上盖快捷按钮。只认真鼠标：触屏轻点会先补一串假的鼠标事件，按 :hover 或 mouseenter 弹按钮，
  // 同一下就点中“弃掉”，暗牌给对方看见（走查 11）；放大层也会在点开的大图关掉后留在地图上（走查 13）。
  const [peek, setPeek] = useState<{ id: string; rect: DOMRect } | null>(null);
  const peekCard = peek ? p.cards.find((c) => c.id === peek.id) : undefined;
  // 指着的牌被挪出这一排（打出、弃掉、放回牌库）时收不到离开事件，放大层也要跟着关。
  useEffect(() => {
    if (peek && !peekCard) setPeek(null);
  }, [peek, peekCard]);
  // 点开的大图：按钮都在大图里，触屏也能用；牌被挪出这一排（打出、弃掉、撤销）大图就跟着关。
  const [pinned, setPinned] = useState<{ id: string; rect: DOMRect } | null>(null);
  const openCard = pinned ? p.cards.find((c) => c.id === pinned.id) : undefined;
  const { armed, press } = useArm();
  // 有使用条件、能用的棋子不止一枚的指令牌：在大图里点选由哪一枚打出（#901）。
  const [userOf, setUserOf] = useState<Record<string, string>>({});
  useEffect(() => {
    if (pinned && !openCard) setPinned(null);
  }, [pinned, openCard]);
  useEsc(() => setPinned(null));
  // 点大图和这张牌以外的地方就关掉；点这张牌本身由牌的点击来开关。
  useEffect(() => {
    if (!pinned) return;
    const onDown = (e: PointerEvent) => {
      const t = e.target instanceof Element ? e.target : null;
      if (t?.closest(".peek.pinned") || t?.closest(`[data-card="${pinned.id}"]`)) return;
      setPinned(null);
    };
    document.addEventListener("pointerdown", onDown);
    return () => document.removeEventListener("pointerdown", onDown);
  }, [pinned]);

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
  /**
   * 遭遇战手里的指令牌（#901）：打出、排进同一时点、从队里拿掉，弃掉和放回照旧。
   * 有使用条件时：能用的只有一枚就是它；有几枚要在大图里点选（悬停时点“打出”先打开大图）；一枚都没有就不能打。
   */
  const commandTools = (c: CardInstance, def: CardDef, cmd: Commands, big: boolean): ReactNode => {
    const handMoves = p.borrowed
      ? null
      : moves.hand
          .filter((m) => m.to !== "play")
          .map((m) => (
            <button key={m.label} onClick={() => p.onMove(c, m.to, m.toTop)}>
              {m.label}
            </button>
          ));
    // 只能等询问的牌：自己手里的只留弃掉、放回；借来的什么按钮都没有。
    if (cmd.answerOnly(def)) return handMoves && <>{handMoves}</>;
    const users = cmd.users(def);
    const figureId = users === null ? undefined : users.length === 1 ? users[0].id : users.find((u) => u.id === userOf[c.id])?.id;
    const ready = users === null || Boolean(figureId);
    const none = users !== null && users.length === 0 ? "没有能用这张牌的本方棋子" : undefined;
    const queued = cmd.queue.some((q) => q.cardId === c.id);
    const sameName = !queued && cmd.queue.some((q) => p.defs.get(cmd.cards.find((x) => x.id === q.cardId)?.defId ?? "")?.name === def.name);
    const play: CommandPlay = { cardId: c.id, ...(figureId ? { figureId } : {}) };
    // 悬停时还没选使用者：先打开大图选。
    const open = () => {
      const el = document.querySelector(`[data-card="${c.id}"]`);
      if (el) setPinned({ id: c.id, rect: el.getBoundingClientRect() });
    };
    const act = (f: () => void) => (ready ? f : open);
    return (
      <>
        {big && users && users.length > 1 && (
          <span className="command-users">
            {users.map((u) => (
              <button key={u.id} aria-pressed={figureId === u.id} onClick={() => setUserOf((m) => ({ ...m, [c.id]: u.id }))}>
                {u.name}
              </button>
            ))}
          </span>
        )}
        {cmd.queue.length === 0 ? (
          <>
            <button disabled={Boolean(none) || (big && !ready)} title={none} onClick={act(() => cmd.play([play]))}>
              打出
            </button>
            <button disabled={Boolean(none) || (big && !ready)} title={none} onClick={act(() => cmd.setQueue([play]))}>
              同时打出
            </button>
          </>
        ) : queued ? (
          <button onClick={() => cmd.setQueue(cmd.queue.filter((q) => q.cardId !== c.id))}>移出同时打出</button>
        ) : (
          <button disabled={Boolean(none) || sameName || (big && !ready)} title={none ?? (sameName ? "同一时点不能打出两张同名指令牌" : undefined)} onClick={act(() => cmd.setQueue([...cmd.queue, play]))}>
            加入同时打出
          </button>
        )}
        {handMoves}
      </>
    );
  };
  /** 一张牌能做的事：鼠标指着时盖在小卡上，点开时放在大图下面，两处同一组按钮。没有能做的就是 null。 */
  const toolsFor = (c: CardInstance, big = false): ReactNode => {
    const def = c.defId ? p.defs.get(c.defId) : undefined;
    const agenda = p.onAgenda && c.ownedCardId && def?.preparation?.agendaKind ? c.ownedCardId : null;
    const spent = Boolean(c.exhaustedForTask);
    if (!p.mine || p.disabled || c.disabled) return null;
    if (agenda) return agendaTools(c, agenda);
    if (p.commands && p.kind === "hand" && def?.deck === "command") return commandTools(c, def, p.commands, big);
    return (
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
        {/* 补给牌只能自己用：不给收回手牌，弃掉或移出游戏都行。英雄的个人牌留在英雄区，也不给收回手牌（审计 TAU-051）。 */}
        {/* 供应附属牌由小组效果换和还，挪走服务器不收，只留横置。 */}
        {moves[p.kind]
          .filter((m) => !c.supplyAttachment && (!c.supply || m.to === "discard") && !(p.hero && m.to === "hand"))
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
    );
  };
  const bigCard = (c: CardInstance, rect: DOMRect, tools?: ReactNode) => {
    const def = c.defId ? p.defs.get(c.defId) : undefined;
    return (
      def && (
        <CardPeek
          def={def}
          rect={rect}
          seat={p.seat}
          manual={isManual(c)}
          copyOf={c.commandOriginalDefId ? p.defs.get(c.commandOriginalDefId) : undefined}
          weapon={weaponOf(p.cards, p.defs, c)}
          tools={tools}
        />
      )
    );
  };
  return (
    <>
      <ul className={p.borrowed ? `card-row ${p.kind} borrowed ${p.seat}` : `card-row ${p.kind}`}>
        {p.cards.map((c) => {
          const def = c.defId ? p.defs.get(c.defId) : undefined;
          const agenda = p.onAgenda && c.ownedCardId && def?.preparation?.agendaKind ? c.ownedCardId : null;
          const off = p.disabled || c.disabled;
          // 横置（这一轮用过，激活开始时自动复位）和本任务用掉（到任务结束都不能再用）分开画。
          const spent = Boolean(c.exhaustedForTask);
          // 借来打出、还在本方场上的牌（#1034）照原属方的颜色画。
          const color = c.commandReturnSeat ?? p.seat;
          // 复制别的指令牌打出的（#1048）：牌面画被复制的那张，按它结算；角上标“复制”，放大时写明实体牌。
          const copyOf = c.commandOriginalDefId ? p.defs.get(c.commandOriginalDefId) : undefined;
          const tools = peek?.id === c.id && pinned?.id !== c.id && toolsFor(c);
          // 点牌开大图（再点一下关）；鼠标点的是小卡上的快捷按钮就只做那件事。暗牌没有牌面，不开。
          const toggle = (el: HTMLElement) => def && setPinned(pinned?.id === c.id ? null : { id: c.id, rect: el.getBoundingClientRect() });
          return (
            <li
              key={c.id}
              data-card={c.id}
              className={["mini-card", color, c.exhausted && !spent && "exhausted", spent && "spent", c.supply && "supply", agenda && !c.faceUp && "secret", off && "disabled", pinned?.id === c.id && "open"]
                .filter(Boolean)
                .join(" ")}
              tabIndex={def ? 0 : undefined}
              aria-expanded={def ? pinned?.id === c.id : undefined}
              onPointerEnter={(e) => e.pointerType === "mouse" && setPeek({ id: c.id, rect: e.currentTarget.getBoundingClientRect() })}
              onPointerLeave={() => setPeek(null)}
              // 触屏笔记本：鼠标停在牌上、快捷按钮还盖着时用手指点，也只开大图。按下就先撤掉按钮，抬手那一下点到的是牌。
              onPointerDown={(e) => e.pointerType !== "mouse" && setPeek(null)}
              onClick={(e) => !(e.target instanceof Element && e.target.closest("button")) && toggle(e.currentTarget)}
              onKeyDown={(e) => (e.key === "Enter" || e.key === " ") && e.target === e.currentTarget && (e.preventDefault(), toggle(e.currentTarget))}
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
              ) : isManual(c) ? (
                <i className="card-flag" title="效果按牌面自己处理">
                  手动
                </i>
              ) : (
                copyOf && <i className="card-flag copy">复制</i>
              )}
              {tools && <span className="card-tools">{tools}</span>}
            </li>
          );
        })}
      </ul>
      {openCard && pinned ? bigCard(openCard, pinned.rect, toolsFor(openCard, true)) : peekCard && peek && bigCard(peekCard, peek.rect)}
    </>
  );
}

/**
 * 卡旁边的放大层，玩家导入的卡图上的字才看得清；有中文就在卡下面附上译文。
 * 悬停时只看；点开时（tools）大图下面放这张牌的按钮，能点。手机横屏时说明和按钮排到牌的右边（peek-side）。
 */
export function CardPeek({ def, rect, seat, manual, copyOf, weapon, tools, onClose }: { def: CardDef; rect: DOMRect; seat: Seat; manual?: boolean; copyOf?: CardDef; weapon?: string | null; tools?: ReactNode; onClose?: () => void }) {
  return (
    <Peek rect={rect} width={220} wide={508} pinned={tools !== undefined} onClose={onClose}>
      <div className={`card-peek mini-card ${seat}`}>
        <CardFace def={def} />
      </div>
      <div className="peek-side">
        <div className="peek-notes">
          <ZhNote name={def.name} nameZh={def.nameZh} text={def.textZh} />
          {manual && <p className="peek-manual">平台不替这张牌结算，用的时候按牌面自己处理。</p>}
          {weapon && <p className="peek-manual">装在「{weapon}」上。</p>}
          {copyOf && <p className="peek-manual">实体牌是「{zhName(copyOf)}」，按这张结算。</p>}
        </div>
        {tools && <div className="peek-tools">{tools}</div>}
      </div>
    </Peek>
  );
}
