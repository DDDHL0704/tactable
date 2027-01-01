// 战役整备（契约第 12 节）：开局设置、整备时的买卖、两方持有的牌和余额、手动修正、结算时选英雄领奖励。
// 规则判断（牌价、余额够不够、能不能卖）以后端为准，这里只按同样的口径把按钮摆对，后端拒绝时显示原话。

import { Fragment, useRef, useState, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { CampaignSide, CardDef, ItemCategory, Resource, Seat, UnitDef } from "../api/types";
import { origName, zhName } from "../table/labels";
import { FadeList } from "../ui/EdgeFade";
import { useCardLook } from "./cardLook";
import { CardTrips } from "./CardTrips";
import { classCards } from "./classCards";
import type { Mount } from "./mounts";
import { shopGoods } from "./shopPrice";
import { useArm } from "./StoryParts";
import { sideName, type CampaignHero, type CardGrant, type MissionLoadout, type MissionLoadoutView, type OwnedCard, type PreparationDeck, type PreparationState, type ResourceGrant, type Storybook, type StoryPreparation, type WeaponAttachment } from "./story";

export type CardIndex = Map<string, CardDef>;
export const cardIndex = (cards: CardDef[] | undefined): CardIndex => new Map((cards ?? []).map((c) => [c.id, c]));

export const RESOURCE_NAME: Record<Resource, string> = { xp: "经验值", credits: "信用点", influence: "影响力" };

/** 一方的余额：按资源和英雄找唯一一行，没有就是 0。 */
export const balance = (side: CampaignSide, resource: Resource, heroId?: string | null) =>
  side.values.find((v) => v.resource === resource && (v.heroId ?? null) === (heroId ?? null))?.value ?? 0;

/** 余额行由整备接口维护，存档 PUT 和结算都不收它们的改动；编辑资料时拿出去，改完接回最新的。 */
export const plainSide = (s: CampaignSide): CampaignSide => ({ ...s, values: s.values.filter((v) => !v.resource) });
export const ledgerSide = (s: CampaignSide): CampaignSide => ({ values: s.values.filter((v) => v.resource), items: [] });
export const withLedger = (plain: CampaignSide, from: CampaignSide): CampaignSide => ({ ...plain, values: [...plain.values, ...ledgerSide(from).values] });

export const heroName = (h: CampaignHero) => h.nameZh?.trim() || h.name;
const cardName = (cards: CardIndex, id: string) => {
  const c = cards.get(id);
  return c ? zhName(c) : id;
};
/** 悬停看牌面文字，没有中文时看原文。 */
const cardTip = (cards: CardIndex, id: string) => {
  const c = cards.get(id);
  return c ? c.textZh?.trim() || c.text?.trim() || origName(c) : undefined;
};

/**
 * 牌堆在界面上的叫法：先用牌堆自己的显示名（nameZh、name）；都没有时，组里的卡都在同一个目录（cards[].deck）
 * 而且别的同类牌堆不用这个目录就用目录名；还分不出来就不写名字，只列组里的牌。
 */
export function deckTitle(deck: PreparationDeck, decks: PreparationDeck[], cards: CardIndex) {
  const own = deck.nameZh?.trim() || deck.name?.trim();
  if (own) return own;
  const dirs = deck.cardIds.map((id) => cards.get(id)?.deck?.trim()).filter(Boolean);
  const common = dirs.length > 0 && dirs.every((d) => d === dirs[0]) ? dirs[0] : null;
  const shared = common && decks.some((d) => d !== deck && d.kind === deck.kind && d.cardIds.some((id) => cards.get(id)?.deck?.trim() === common));
  return common && !shared ? common : null;
}

/** 指挥官方选的职业组：开局后存档不再给组 ID，按手里的起始牌认。 */
export const commanderDeck = (config: StoryPreparation, owned: OwnedCard[]) =>
  config.decks.find((d) => d.kind === "commanderClass" && (d.startingCardIds ?? []).some((id) => owned.some((o) => o.seat === "p1" && !o.heroId && o.cardDefId === id)));

/**
 * 英雄方本轮买过、还没撤销的商店物品（#237）：有就不能再卖，规则是先卖后买；撤销完本轮买的物品又能卖。
 * 整备流水不分轮：一轮从最近一次任务结束后开始，所以只看 since 之后的记录。
 * 撤销按持有实例对回买入，撤销出售的那条对不上本轮的买入，不影响。
 */
export function boughtItemsThisRound(log: PreparationState["log"], since: string | null): boolean {
  const from = since ? Date.parse(since) : -Infinity;
  const open = new Set<string>();
  for (const e of log ?? []) {
    const t = e.transaction;
    if (e.seat !== "p2" || !t || t.resource !== "credits" || Date.parse(e.at) <= from) continue;
    if (t.kind === "buy") open.add(t.ownedCardId);
    else if (t.kind === "undo") open.delete(t.ownedCardId);
  }
  return open.size > 0;
}

/**
 * 本轮买物品时减过价的几笔：买的牌、实付和原价。减价有首笔减免（#333，只给第一笔）和只给某张牌的减价（#1158，
 * 那张不一定是第一笔买），所以每笔都看，实付低于原价就算。
 * 和上面同样按 since 切出本轮、按持有实例对掉撤销。
 */
export function discountedBuys(log: PreparationState["log"], since: string | null, cards: CardIndex) {
  const from = since ? Date.parse(since) : -Infinity;
  const open = new Map<string, { cardDefId: string; paid: number }>();
  for (const e of log ?? []) {
    const t = e.transaction;
    if (e.seat !== "p2" || !t || t.resource !== "credits" || Date.parse(e.at) <= from) continue;
    if (t.kind === "buy") open.set(t.ownedCardId, { cardDefId: t.cardDefId, paid: -t.delta });
    else if (t.kind === "undo") open.delete(t.ownedCardId);
  }
  return [...open.values()].flatMap((b) => {
    const cost = cards.get(b.cardDefId)?.cost ?? 0;
    return b.paid < cost ? [{ ...b, cost }] : [];
  });
}

/**
 * 英雄方卖牌得多少信用点，和后端同一口径：牌上写了固定售价（sellFor，#915）就用它，否则半价向上取整到倍数，
 * 无标价可卖的和职业牌里的物品（买的时候花的是经验，不能折成信用点）给固定数；不能卖返回 null。固定售价只改卖多少，能不能卖照旧。
 */
export function sellPrice(card: CardDef | undefined, config: StoryPreparation): number | null {
  if (!card || !config.shop || card.preparation?.agendaKind) return null;
  const shopCard = config.decks.some((d) => d.kind === "shop" && d.cardIds.includes(card.id));
  if (!(card.preparation?.sellable ?? shopCard)) return null;
  if (card.preparation?.sellFor != null) return card.preparation.sellFor;
  const classItem = config.decks.some((d) => d.kind === "heroClass" && d.cardIds.includes(card.id));
  if (card.preparation?.sellUnpriced || classItem) return config.shop.sellUnpricedFor;
  if (card.cost == null || card.cost < 0) return null;
  const step = config.shop.sellRoundUpTo;
  return Math.ceil(card.cost / (2 * step)) * step;
}

/**
 * 开局设置：指挥官方选一套职业和规定数量的议程套组，确定后后端一次发起始牌和起始余额，之后才能开第一关。
 * 英雄方此时还进不了存档（要在第一关房间里入座才绑定），万一看到就只等着。
 */
export function PrepSetup(props: { book: Storybook; prep: PreparationState; cards: CardIndex; you: Seat; busy: boolean; onSetup: (deckId: string, setIds: string[]) => void }) {
  const { book, prep, cards, you, busy, onSetup } = props;
  const decks = book.preparation?.decks ?? [];
  const pick = (ids: string[] | null | undefined) => (ids ?? []).map((id) => decks.find((d) => d.id === id)).filter((d): d is PreparationDeck => Boolean(d));
  const commanders = pick(prep.commanderDeckIds);
  const agendas = pick(prep.agendaSetIds);
  const need = prep.agendaSetsToChoose ?? book.preparation?.agenda?.setsToChoose ?? 0;
  const [deck, setDeck] = useState<string | null>(commanders.length === 1 ? commanders[0].id : null);
  const { look, layer } = useCardLook("p1");
  // 要选的套数不少于可选的（基础战役六选六）时默认全选，不用一套套点。
  const [sets, setSets] = useState<string[]>(() => (need > 0 && need >= agendas.length ? agendas.map((d) => d.id) : []));
  if (you !== "p1")
    return (
      <section className="prep-panel">
        <p className="prep-wait">
          <span className="cp-live" />等{sideName(book, "p1")}选职业和议程
        </p>
      </section>
    );
  const toggle = (id: string) => setSets((cur) => (cur.includes(id) ? cur.filter((x) => x !== id) : cur.length < need ? [...cur, id] : cur));
  /** 一个选项：牌堆名，下面列组里的牌；起始牌不标价。点牌名看牌，点别处选这一套；选满了，没选上的照样能看牌。 */
  const option = (d: PreparationDeck, on: boolean, click: () => void, disabled = false) => (
    <li key={d.id} className="prep-option" data-on={on || undefined}>
      <button className="prep-pick" aria-pressed={on} disabled={disabled} onClick={click}>
        {deckTitle(d, decks, cards) ?? (on ? "已选" : "选这套")}
      </button>
      <span className="prep-deckcards">
        {d.cardIds.map((id) => (
          <button key={id} className="prep-look" {...look(`${d.id}/${id}`, cards.get(id))}>
            {cardName(cards, id)}
            {!d.startingCardIds?.includes(id) && <small>{cards.get(id)?.cost ?? "?"}</small>}
          </button>
        ))}
      </span>
    </li>
  );
  return (
    <section className="prep-panel prep-setup">
      <h3>开局设置</h3>
      <h4>职业</h4>
      <ul className="prep-options">{commanders.map((d) => option(d, deck === d.id, () => setDeck(d.id)))}</ul>
      {need > 0 && (
        <>
          <h4>
            议程<small>
              {sets.length}/{need}
            </small>
          </h4>
          <ul className="prep-options">{agendas.map((d) => option(d, sets.includes(d.id), () => toggle(d.id), !sets.includes(d.id) && sets.length >= need))}</ul>
        </>
      )}
      <footer>
        <button className="primary" disabled={busy || !deck || sets.length !== need} onClick={() => onSetup(deck!, sets)}>
          确定开局
        </button>
      </footer>
      {layer}
    </section>
  );
}

/**
 * 台上的一张牌：能买（出售行里是能卖）、已有，或买不了（写一句原因）。
 * 出售的牌一张持有实例一张（key 是持有实例 ID），cost 是卖了拿回多少。
 * group 是牌所在的一组（商店的档位、出售时谁拿着），每组第一张上面写一次。
 * gone 是这次已经买走、卖掉的，只占着位置。
 * wait 是这一整行还差一步（选给谁、先撤销买的物品）：按钮灰着，原因只在行里写一次，牌上只留悬停提示。
 */
type Tile = { id: string; key?: string; cost: number; was?: number; owned?: boolean; reason?: string; wait?: string; buy?: () => void; sell?: boolean; group?: string; note?: string; gone?: boolean };
/** 等着在底栏确认的那一笔：哪一行哪张牌、给谁、多少钱。 */
export type Asking = { row: string; id: string; to: string | null; cost: number };
/** 问的还是不是这一笔：换了给谁、价钱变了、牌不在了都作废，得重新点。 */
export const askedTile = <T extends Pick<Tile, "id" | "key" | "cost" | "buy">>(asking: Asking | null, tiles: T[], to: string | null): T | undefined =>
  asking && asking.to === to ? tiles.find((t) => (t.key ?? t.id) === asking.id && t.cost === asking.cost && t.buy) : undefined;

/**
 * 刚买走、卖掉的留在原来的位置灰着。服务器马上把它从货架上拿掉，后面的牌往前挪，在同一个地方接着点就会买错下一张。
 * was 是上一次摆的样子，gone 认得出是成交了的；别的原因没了的（换了一批货）不留。撤销回来的照常摆。
 */
export function keptPlaces<T extends Pick<Tile, "id" | "key" | "buy" | "gone">>(was: T[], now: T[], gone: (t: T) => boolean): T[] {
  const idOf = (t: T) => t.key ?? t.id;
  const here = new Set(now.map(idOf));
  const out = [...now];
  was.forEach((t, i) => {
    if (!here.has(idOf(t)) && gone(t)) out.splice(i, 0, { ...t, buy: undefined, gone: true });
  });
  return out;
}

/** 一行：左边是付钱（出售时是进账）的钱包（谁的、什么资源、现在多少），右边一排牌。stage 是它在整备顺序里的哪一步。 */
type Row = { key: string; title: string; resource: Resource; heroId: string | null; stage: "upgrade" | "sell" | "buy"; tiles: Tile[]; extra?: ReactNode };

/**
 * 整备台（契约第 12 节）：英雄方先、指挥官方后，轮到谁谁买，另一方看着。
 * 分两步，由服务器的 classUpgradePending 分开（#1252）：先各自升级职业，点“完成职业升级”以后才抽商店或议程，再买卖。
 * 抽了牌就不能回头升级，所以每一步只摆这一步的牌；没有买得起的职业牌时服务器自己跳过第一步。
 * 关前整理物品要等两方都整备完才有（契约第 12 节），那时整备台已经收起，所以不在这里。
 * 一行一个钱包：每位英雄的职业升级（经验值）、出售和商店（团队信用点）；指挥官方是职业（经验值）和议程（影响力）。
 * 头一笔购买会关掉出售：还有东西能卖时，先在这一行提醒一次，再点一下才成交。
 * 钱包余额写在每行左边，指着一张牌时显示买下后还剩多少；买不了的牌按钮变灰并写原因。牌图指着或点开看大图和中文。
 * 标题下面一行是这次整备的几步，点了滚过去；手机上一行牌就占小半屏，不列出来不知道下面还有什么。
 * 能不能买以服务器为准（availableCardIds、议程待选），这里只把原因说清；服务器拒绝时照常显示原话。
 * 整备牌的待选（#333）摆在标题下面；必须先处理时（choiceRequired）下面的牌只看不买，撤销和完成也收起来。
 * 英雄方整备完、指挥官方开始前，持续议程可能要英雄方回应付不付款（#741）：这时英雄方状态仍是 finished，
 * 指挥官方是 waiting，标题和整备顺序都按“轮到英雄方回应”写，不能看着像已经整备完。
 */
export function PrepRound(props: {
  book: Storybook;
  prep: PreparationState;
  side: CampaignSide;
  owned: OwnedCard[];
  heroes: CampaignHero[];
  cards: CardIndex;
  /** 内容包的单位：取得单位的待选（#826）按选项编号找部署卡。 */
  units: UnitDef[];
  you: Seat;
  busy: boolean;
  /** 指挥官方的议程待选（story.choice，kind 为 campaign.agenda），只在轮到指挥官方时有。 */
  agenda: { id: string; options: { id: string; label: string }[] } | null;
  /** 本席的整备牌待选（story.choice，kind 为 campaign.preparation），只在轮到本席时有。 */
  effect: { id: string; prompt: string; options: { id: string; label: string }[]; order: { cardDefId: string; label: string }[] } | null;
  /** 英雄方本轮买物品时减过价的几笔：买的哪张、实付多少、原价多少；指挥官方给空数组。 */
  discounted: { cardDefId: string; paid: number; cost: number }[];
  /** 英雄方能卖但这会儿不让卖的原因（本轮已开始买物品、要先处理整备牌）。 */
  sellBlock: string | null;
  /** 英雄方每件改装装在哪、还能装哪；onMount 的武器写空串是先不装。 */
  mounts: Mount[];
  onMount: (modId: string, weaponId: string) => void;
  onEffect: (optionId: string) => void;
  onBuy: (cardDefId: string, heroId: string | null) => void;
  onSell: (ownedCardId: string) => void;
  onAgenda: (optionId: string) => void;
  onUndo: () => void;
  onFinishClass: () => void;
  onFinish: () => void;
}) {
  const { book, prep, side, owned, heroes, cards, units, you, busy, agenda, effect, discounted, sellBlock, mounts, onMount, onEffect, onBuy, onSell, onAgenda, onUndo, onFinishClass, onFinish } = props;
  const { armed, press } = useArm();
  // 会关掉出售的那一笔：点了先选中，在底栏确认。底栏钉在窗口底边，滚到哪儿都看得见，也不会自己变回去。
  const [asking, setAsking] = useState<Asking | null>(null);
  const [receiver, setReceiver] = useState<string | null>(heroes.length === 1 ? heroes[0].id : null);
  // 指着（或用键盘选中）的那张牌；买下后牌变成“已有”，预览自然不再显示。
  const [hover, setHover] = useState<{ row: string; id: string } | null>(null);
  const { look, layer } = useCardLook(you);
  const root = useRef<HTMLElement>(null);
  const placed = useRef(new Map<string, Tile[]>());
  const config = book.preparation!;
  const foe: Seat = you === "p1" ? "p2" : "p1";
  const status = prep.status!;
  const mine = status[you];
  const live = mine === "inProgress";
  const upgrading = live && Boolean(prep.classUpgradePending);
  // 英雄方完成了、指挥官方还排在后面：服务器把当前席位交给了英雄方回应待选（#741），只有这一种情况会这样。
  const responding = status.p2 === "finished" && status.p1 === "waiting";
  const turnOf = (s: Seat) => (responding && s === "p2" ? "inProgress" : status[s]);
  // 轮到自己、又没有必须先处理的整备牌待选，才能买卖。
  const acting = live && !prep.choiceRequired;
  const avail = new Set(prep.availableCardIds ?? []);
  const costOf = (id: string) => cards.get(id)?.cost ?? 0;

  const classTiles = (deck: PreparationDeck | undefined, heroId: string | null, wallet: number): Tile[] =>
    classCards(deck, heroId, wallet, { you, owned, cards, avail, acting }).map(({ open, lack, ...t }) => ({
      ...t,
      reason: lack && (lack.cards ? `先要${lack.cards.map((n) => `「${n}」`).join("")}` : lack.xp ? `差 ${lack.xp} 经验值` : "不再提供"),
      buy: open ? () => onBuy(t.id, heroId) : undefined,
    }));

  const rows: Row[] = [];
  // 还没轮到自己时照样能先看职业牌；升级做完了就收起来（指挥官方做完升级、等英雄方回应时又会排到后面）。
  const classOpen = upgrading || (mine === "waiting" && !responding);
  if (you === "p2") {
    for (const h of classOpen ? heroes : []) {
      const deck = config.decks.find((d) => d.kind === "heroClass" && d.unitDefId === h.unitDefId);
      rows.push({ key: `xp:${h.id}`, title: heroName(h), resource: "xp", heroId: h.id, stage: "upgrade", tiles: classTiles(deck, h.id, balance(side, "xp", h.id)) });
    }
  } else {
    const deck = commanderDeck(config, owned);
    if (classOpen) rows.push({ key: "xp:", title: "职业", resource: "xp", heroId: null, stage: "upgrade", tiles: classTiles(deck, null, balance(side, "xp")) });
    if (acting && agenda) {
      const wallet = balance(side, "influence");
      rows.push({
        key: "influence:",
        title: "议程",
        resource: "influence",
        heroId: null,
        stage: "buy",
        tiles: agenda.options
          .filter((o) => o.id.startsWith("agenda:"))
          .map((o) => {
            const id = o.id.slice("agenda:".length);
            const cost = costOf(id);
            return cost > wallet ? { id, cost, reason: `差 ${cost - wallet} ${RESOURCE_NAME.influence}` } : { id, cost, buy: () => onAgenda(o.id) };
          }),
      });
    }
  }
  // 英雄方能卖的物品（团队和各英雄手里的）：一件持有实例一张牌，按谁拿着分组，英雄按出场顺序、团队的放最后。
  // 卖的钱进团队信用点，所以这一行的钱包也是信用点。
  if (you === "p2" && live && !upgrading) {
    const at = (o: OwnedCard) => {
      const i = heroes.findIndex((h) => h.id === o.heroId);
      return i < 0 ? heroes.length : i;
    };
    const sellable = owned.filter((o) => o.seat === "p2" && sellPrice(cards.get(o.cardDefId), config) !== null).sort((a, b) => at(a) - at(b));
    if (sellable.length)
      rows.push({
        key: "sell:",
        title: "出售",
        resource: "credits",
        heroId: null,
        stage: "sell",
        tiles: sellable.map((o) => {
          const tile = { id: o.cardDefId, key: o.id, cost: sellPrice(cards.get(o.cardDefId), config)!, sell: true, group: at(o) < heroes.length ? heroName(heroes[at(o)]) : "团队" };
          return sellBlock ? { ...tile, wait: sellBlock } : { ...tile, buy: () => onSell(o.id) };
        }),
        extra: sellBlock && <p className="prep-hint">{sellBlock}</p>,
      });
  }
  // 在售的改装（#679）：按选好的接收英雄写现在能装在哪几件武器上，没有就说一句；只是提示，照样能买（买了先暂存）。
  // 服务器没给这张牌的候选（不是改装、旧服务器）就不写。
  const fitNote = (cardDefId: string, heroId: string) => {
    const targets = prep.shopModificationTargets?.[cardDefId];
    if (!targets) return undefined;
    const weapons = targets.find((t) => t.heroId === heroId)?.weaponOwnedCardIds ?? [];
    const names = weapons.map((w) => owned.find((o) => o.id === w)).flatMap((o) => (o ? [cardName(cards, o.cardDefId)] : []));
    return names.length ? `可装在${names.join("、")}` : "这名英雄目前没有能装的武器";
  };
  // 商店双方都看得到；只有英雄方轮到自己时能买，买的东西给哪位英雄在这一行上面选一次。
  const shop = (prep.shopOffers ?? []).filter((t) => t.cardDefIds.length > 0);
  if (shop.length && (you === "p2" || mine === "waiting")) {
    const wallet = you === "p2" ? balance(side, "credits") : 0;
    const buyable = you === "p2" && acting;
    // 首件减免：每张牌都可能是第一笔，所以都按减后的价摆，原价划掉。
    // 只给某张牌的减价（#1158）在那张上再叠一层；检索单开的档位（searchOnly）只有那一张，照常列。
    const off = buyable ? (prep.firstShopDiscount ?? 0) : 0;
    const item = buyable ? prep.itemDiscount : null;
    rows.push({
      key: "credits:",
      title: "商店",
      resource: "credits",
      heroId: null,
      stage: "buy",
      tiles: shop.flatMap((t) =>
        shopGoods(t.cardDefIds, { cards, wallet, avail, firstOff: off, itemOff: item }).map(({ id, cost, was, lack, gone }): Tile => {
          // 有几档时每档第一张上面写档位。
          const group = shop.length > 1 ? `${t.tier} 档` : undefined;
          if (!buyable) return { id, cost: was ?? cost, group };
          if (lack) return { id, cost, was, group, reason: `差 ${lack} ${RESOURCE_NAME.credits}` };
          if (gone) return { id, cost, was, group, reason: "现在不能买" };
          if (!receiver) return { id, cost, was, group, wait: "先选给谁" };
          return { id, cost, was, group, note: fitNote(id, receiver), buy: () => onBuy(id, receiver) };
        }),
      ),
      extra: (
        <>
          {off > 0 ? (
            <p className="prep-deal">首件物品减 {off}</p>
          ) : (
            you === "p2" &&
            discounted.map((d, i) => (
              <p key={i} className="prep-deal">
                「{cardName(cards, d.cardDefId)}」减 {d.cost - d.paid}，实付 {d.paid}
              </p>
            ))
          )}
          {buyable && heroes.length > 1 && (
            <p className={receiver ? "prep-to" : "prep-to ask"}>
              {receiver ? "给" : "先选给谁，再买"}
              {heroes.map((h) => (
                <button key={h.id} className="prep-hero" data-at={`who:${h.id}`} aria-pressed={receiver === h.id} onClick={() => (setReceiver(h.id), setAsking(null))}>
                  {heroName(h)}
                </button>
              ))}
            </p>
          )}
        </>
      ),
    });
  }

  for (const r of rows) {
    if (r.stage === "upgrade") continue;
    r.tiles = keptPlaces(placed.current.get(r.key) ?? [], r.tiles, (t) => (t.sell ? prep.log?.some((e) => e.transaction?.kind === "sell" && e.transaction.ownedCardId === t.key) === true : owned.some((o) => o.seat === you && o.cardDefId === t.id)));
    placed.current.set(r.key, r.tiles);
  }

  // 头一笔购买会关掉出售：还有能卖的才提醒。
  const sellOpen = rows.some((r) => r.stage === "sell" && r.tiles.some((t) => t.buy));
  const askRow = sellOpen ? rows.find((r) => r.key === asking?.row) : undefined;
  const ask = askedTile(asking, askRow?.tiles ?? [], receiver);
  const settle = () => {
    setAsking(null);
    ask!.buy!();
  };
  // 刚买到、还没说装哪儿的改装，一次问一件。
  const toMount = acting && !upgrading ? mounts.filter((m) => !m.on && !m.asked && m.can.length > 0).at(-1) : undefined;

  // 这次整备的几步，按做的先后；这会儿没有的（还没到、已经过了、没有能卖的）灰着。
  const steps = [
    { name: you === "p2" ? "升级" : "职业", row: rows.find((r) => r.stage === "upgrade") },
    you === "p2" ? { name: "出售", row: rows.find((r) => r.key === "sell:") } : { name: "议程", row: rows.find((r) => r.key === "influence:") },
    { name: "商店", row: rows.find((r) => r.key === "credits:") },
    // 指挥官方没有自己的商店，只在等英雄方时能看。
  ].filter((s) => you === "p2" || s.row || s.name !== "商店");
  const goTo = (key: string) => root.current?.querySelector(`[data-row="${key}"]`)?.scrollIntoView({ behavior: "smooth", block: "start" });

  // 整备顺序：英雄方、指挥官方，一步一格。
  const turns: Seat[] = ["p2", "p1"];
  const title = live
    ? upgrading
      ? "轮到你升级职业"
      : "轮到你整备"
    : responding
      ? you === "p2"
        ? "轮到你回应"
        : `等${sideName(book, foe)}回应`
      : mine === "finished"
        ? `你已完成整备，等${sideName(book, foe)}`
        : `等${sideName(book, foe)}整备`;

  return (
    <section ref={root} className={`prep-panel prep-round ${you}${live || (responding && you === "p2") ? " live" : ""}`}>
      <header>
        <h3>{title}</h3>
        <ol className="prep-turns">
          {turns.map((s) => (
            <li key={s} className={`${s} ${turnOf(s)}`} title={turnOf(s) === "finished" ? "已完成" : turnOf(s) === "inProgress" ? (status[s] === "finished" ? "回应中" : "整备中") : "排在后面"}>
              {sideName(book, s)}
            </li>
          ))}
        </ol>
      </header>
      {mine !== "finished" && (upgrading || rows.length > 1) && (
        <nav className="prep-steps">
          {steps.map((s) => (
            <button key={s.name} disabled={!s.row} onClick={() => goTo(s.row!.key)}>
              {s.name}
            </button>
          ))}
        </nav>
      )}
      {effect && <EffectChoice effect={effect} owned={owned} cards={cards} units={units} you={you} busy={busy} onPick={onEffect} />}
      {mine !== "finished" && rows.map(row)}
      {acting && (
        <footer>
          {!ask && toMount && (
            <p className="prep-mount">
              「{cardName(cards, toMount.mod.cardDefId)}」装在
              {toMount.can.map((w) => (
                <button key={w.id} onClick={() => onMount(toMount.mod.id, w.id)}>
                  {cardName(cards, w.cardDefId)}
                </button>
              ))}
              <button className="ghost" onClick={() => onMount(toMount.mod.id, "")}>
                先不装
              </button>
            </p>
          )}
          {ask ? (
            // 两组键各是各的：不然“完成整备”的黄底会留在“算了”上慢慢褪，字看不清。
            <Fragment key="ask">
              <p className="prep-warn">买下后，本轮就不能再卖东西了</p>
              <button className="ghost" onClick={() => setAsking(null)}>
                算了
              </button>
              <button className="primary" disabled={busy} onClick={settle}>
                买下「{cardName(cards, ask.id)}」{askRow!.key === "credits:" && heroes.length > 1 && `给${heroName(heroes.find((h) => h.id === receiver)!)}`}
              </button>
            </Fragment>
          ) : (
            <Fragment key="done">
              <button className="ghost" disabled={busy || prep.canUndo === false} title={prep.canUndo === false ? "现在没有能撤销的买卖" : "退回本方最近一笔买卖"} onClick={onUndo}>
                撤销上一笔
              </button>
              {upgrading ? (
                <button className="primary" disabled={busy} onClick={() => press("finish-class", onFinishClass)}>
                  {armed === "finish-class" ? "这次不能再升级，再点一次" : "完成职业升级"}
                </button>
              ) : (
                <button className="primary" disabled={busy} onClick={() => press("finish", onFinish)}>
                  {armed === "finish" ? "这次不能再买卖，再点一次" : "完成整备"}
                </button>
              )}
            </Fragment>
          )}
        </footer>
      )}
      {layer}
      <CardTrips log={prep.log} cards={cards} />
    </section>
  );

  /** 一行钱包和一排牌。指着能买（能卖）的牌时，钱包划掉旧数、写成交后的数。 */
  function row(r: Row) {
    const now = r.resource === "credits" && you !== "p2" ? null : balance(side, r.resource, r.heroId);
    const pointed = askRow === r && ask ? ask : hover?.row === r.key ? r.tiles.find((t) => (t.key ?? t.id) === hover.id && t.buy) : undefined;
    const after = pointed && now !== null ? now + (pointed.sell ? pointed.cost : -pointed.cost) : null;
    const lose = r.stage === "buy" && sellOpen;
    return (
      <section key={r.key} className="prep-row" data-row={r.key}>
        <header className="prep-purse">
          <h4>{r.title}</h4>
          {now !== null && (
            <p>
              <b className={after !== null ? "was" : undefined}>{now}</b>
              {after !== null && <b className="after">{after}</b>}
              <small>{RESOURCE_NAME[r.resource]}</small>
            </p>
          )}
        </header>
        <div className="prep-shelf">
          {r.extra}
          <FadeList className="prep-cards">
            {r.tiles.map((t, i) => {
              const id = t.key ?? t.id;
              const arm = `${r.key}/${id}`;
              const image = cards.get(t.id)?.image;
              const state = t.owned || t.gone ? "owned" : t.buy ? "open" : t.reason ? "blocked" : "view";
              const left = now !== null ? now - t.cost : null;
              const verb = t.sell ? "卖" : "买";
              return (
                <li
                  key={id}
                  data-at={t.sell ? `own:${id} own:${t.id}` : `shelf:${t.id}`}
                  className={t === ask ? `${state} asking` : state}
                  data-group={t.group && r.tiles.findIndex((x) => x.group === t.group) === i ? t.group : undefined}
                  onPointerEnter={() => setHover({ row: r.key, id })}
                  onPointerLeave={() => setHover(null)}
                >
                  <figure className="prep-art">
                    <button className="prep-zoom" aria-label={`看${cardName(cards, t.id)}`} {...look(arm, cards.get(t.id))}>
                      {image ? <img src={assetUrl(image)} alt="" loading="lazy" draggable={false} /> : <span>{cardName(cards, t.id)}</span>}
                    </button>
                    <b className="prep-cost">
                      {t.was !== undefined && <s>{t.was}</s>}
                      {t.sell ? `+${t.cost}` : t.cost}
                    </b>
                  </figure>
                  <span className="prep-name">{cardName(cards, t.id)}</span>
                  {t.note && !t.gone && <small className="prep-fit">{t.note}</small>}
                  {t.owned || t.gone ? (
                    <span className="prep-note">{t.owned ? "已有" : t.sell ? "已经卖了" : "已经买了"}</span>
                  ) : t.buy ? (
                    <button
                      disabled={busy}
                      onFocus={() => setHover({ row: r.key, id })}
                      onBlur={() => setHover(null)}
                      onClick={t === ask ? settle : lose ? () => setAsking({ row: r.key, id, to: receiver, cost: t.cost }) : t.buy}
                    >
                      {verb}
                      {!t.sell && (
                        <small>
                          买后剩 {left} <span>{RESOURCE_NAME[r.resource]}</span>
                        </small>
                      )}
                    </button>
                  ) : t.wait ? (
                    <button disabled title={t.wait}>
                      {verb}
                    </button>
                  ) : (
                    t.reason && (
                      <button disabled title={t.reason}>
                        {t.reason}
                      </button>
                    )
                  )}
                </li>
              );
            })}
          </FadeList>
        </div>
      </section>
    );
  }
}

/** 直接列手里的牌只有两种问法：用哪张，总能跳过；议程超过上限要弃哪张，没有跳过，点下去牌就没了。 */
export const ownedVerb = (options: { id: string }[]) => (options.some((o) => o.id === "skip") ? "使用" : "弃掉");

/**
 * 整备牌待选（#333）：服务器给什么选项就摆什么。指着一张牌的选项（用哪张整备牌、放回哪张议程、换哪张支线、加哪张物品）
 * 摆成牌，别的（支付、选牌堆、完成、跳过、取消）摆成一排按钮，跳过和取消用淡一档的样子。选项 ID 的写法见契约第 12 节：
 * 持有实例 ID 是挑整备牌，keep:、card: 后面是牌的 ID。
 * 议程排序时（#338）提示下面先写已放回的顺序，从牌堆顶往下；还没选时不写。
 * 战役取得单位（#826）的选项 ID 是单位定义编号：摆这个单位的部署卡，没有部署卡用头像。
 * 开局发的牌带的待选没有整备轮可放，战役页把它单独摆在星图上面，也用这个组件。
 */
export function EffectChoice(props: {
  effect: { prompt: string; options: { id: string; label: string }[]; order: { cardDefId: string; label: string }[] };
  owned: OwnedCard[];
  cards: CardIndex;
  units: UnitDef[];
  you: Seat;
  busy: boolean;
  onPick: (optionId: string) => void;
}) {
  const { effect, owned, cards, units, you, busy, onPick } = props;
  const { look, layer } = useCardLook(you);
  const cardOf = (id: string) =>
    id.startsWith("keep:") ? id.slice(5) : id.startsWith("card:") ? id.slice(5) : owned.find((o) => o.id === id)?.cardDefId;
  const own = ownedVerb(effect.options);
  const verb = (id: string) => (id.startsWith("keep:") ? "放回" : id.startsWith("card:") ? "选这张" : own);
  const tiles = effect.options.flatMap((o) => {
    const cardDefId = cardOf(o.id);
    if (cardDefId) {
      const card = cards.get(cardDefId);
      return [{ ...o, card, image: card?.image, cost: card?.cost, verb: verb(o.id) }];
    }
    const unit = units.find((u) => u.id === o.id);
    const card = unit?.cardId ? cards.get(unit.cardId) : undefined;
    return unit ? [{ ...o, card, image: card?.image ?? unit.image, cost: undefined, verb: "取得" }] : [];
  });
  const plain = effect.options.filter((o) => !tiles.some((t) => t.id === o.id));
  return (
    <section className="prep-effect">
      <h4>{effect.prompt}</h4>
      {effect.order.length > 0 && (
        <p className="prep-order">
          <span>牌堆顶</span>
          {effect.order.map((c) => (
            <b key={c.cardDefId}>{c.label}</b>
          ))}
        </p>
      )}
      {tiles.length > 0 && (
        <FadeList className="prep-cards">
          {tiles.map((o) => (
            <li key={o.id} className="open">
              <figure className="prep-art">
                <button className="prep-zoom" aria-label={`看${o.label}`} disabled={!o.card} {...look(o.id, o.card)}>
                  {o.image ? <img src={assetUrl(o.image)} alt="" loading="lazy" draggable={false} /> : <span>{o.label}</span>}
                </button>
                {o.cost != null && <b className="prep-cost">{o.cost}</b>}
              </figure>
              <span className="prep-name">{o.label}</span>
              <button disabled={busy} onClick={() => onPick(o.id)}>
                {o.verb}
              </button>
            </li>
          ))}
        </FadeList>
      )}
      {plain.length > 0 && (
        <p className="prep-effect-acts">
          {plain.map((o) => (
            <button key={o.id} className={o.id === "pay" ? "primary" : o.id === "skip" || o.id === "cancel" ? "ghost" : undefined} disabled={busy} onClick={() => onPick(o.id)}>
              {o.label}
            </button>
          ))}
        </p>
      )}
      {layer}
    </section>
  );
}

export const CATEGORY_NAME: Record<ItemCategory, string> = { armor: "护甲", weapon: "武器", equipment: "装备" };
const CATEGORIES: ItemCategory[] = ["armor", "weapon", "equipment"];

export type LoadoutDraft = { to: Record<string, string>; left: string[]; attach: Record<string, string> };

// 草稿放在战役页。面板、顶部保存和开任务用同一份方案，没改过时直接跟着存档走。
export function editLoadout(loadout: MissionLoadoutView, owned: OwnedCard[], cards: CardIndex, changes: LoadoutDraft | null) {
  const plan = loadout.plan;
  const items = loadout.items.flatMap((i) => {
    const o = owned.find((x) => x.id === i.ownedCardId);
    return o?.heroId ? [{ ...i, card: o, from: o.heroId }] : [];
  });
  type Item = (typeof items)[number];
  const byId = new Map(items.map((i) => [i.ownedCardId, i]));
  const weaponOf = (i: Item | undefined) => (i ? cards.get(i.card.cardDefId)?.weapon : undefined);
  const modOf = (i: Item) => cards.get(i.card.cardDefId)?.modification;
  // 已存的改装：方案里写了就按方案，没写按存档现在的装配（上一关留下来的）。
  const saved: WeaponAttachment[] =
    plan?.weaponAttachments ??
    items.flatMap((i) => (i.card.attachedToOwnedCardId ? [{ modificationOwnedCardId: i.ownedCardId, weaponOwnedCardId: i.card.attachedToOwnedCardId }] : []));
  const draft = changes ?? {
    to: Object.fromEntries((plan?.transfers ?? []).map((t) => [t.ownedCardId, t.heroId])),
    left: plan?.leftBehindCardIds ?? [],
    // 改装 → 武器的持有实例，"" 是不装。
    attach: Object.fromEntries(saved.map((a) => [a.modificationOwnedCardId, a.weaponOwnedCardId])),
  };
  const holder = (i: Item) => draft.to[i.ownedCardId] ?? i.from;
  // 改装实际装在哪：选的武器还是同一名英雄拿着才算，转交拆开了就当没装。
  const mountedOn = (i: Item) => {
    const w = byId.get(draft.attach[i.ownedCardId] ?? "");
    return w && weaponOf(w) && holder(w) === holder(i) ? w : undefined;
  };
  const mods = items.filter((i) => modOf(i));
  // 武器留下时，装在上面的改装也留在存档里（服务器同样处理）。
  const withWeapon = (i: Item) => {
    const w = mountedOn(i);
    return !w || !draft.left.includes(w.ownedCardId);
  };
  const carried = (id: string) => !draft.left.includes(id) && (!byId.get(id) || withWeapon(byId.get(id)!));
  // 要提交的方案：只列真换了人的转交；改装每次送完整列表。
  const next: MissionLoadout = {
    transfers: items.filter((i) => holder(i) !== i.from).map((i) => ({ ownedCardId: i.ownedCardId, heroId: holder(i) })),
    leftBehindCardIds: draft.left.filter((id) => byId.has(id)),
    weaponAttachments: mods.flatMap((m) => {
      const w = mountedOn(m);
      return w ? [{ modificationOwnedCardId: m.ownedCardId, weaponOwnedCardId: w.ownedCardId }] : [];
    }),
  };
  const key = (p: MissionLoadout | null, attachments: WeaponAttachment[]) =>
    JSON.stringify([
      (p?.transfers ?? []).map((t) => `${t.ownedCardId}>${t.heroId}`).sort(),
      [...(p?.leftBehindCardIds ?? [])].sort(),
      attachments.map((a) => `${a.modificationOwnedCardId}>${a.weaponOwnedCardId}`).sort(),
    ]);
  const dirty = changes !== null && key(next, next.weaponAttachments ?? []) !== key(plan, saved);
  // 英雄持有的牌（职业牌也算）带 heroMods.modificationSlots 的，给这名英雄每件武器多开槽（#853）。
  // 和服务器一样按转交后的持有者算，留在存档里的牌不算。
  const extraSlots = (heroId: string) =>
    owned.reduce((n, o) => {
      const slots = cards.get(o.cardDefId)?.preparation?.heroMods?.modificationSlots ?? 0;
      const item = byId.get(o.id);
      return slots > 0 && (item ? holder(item) : o.heroId) === heroId && carried(o.id) ? n + slots : n;
    }, 0);
  const slotsOf = (w: Item) => (weaponOf(w)?.modificationSlots ?? 0) + extraSlots(holder(w));
  // 这件改装能装的武器：同一名英雄手里、类型一样、槽没被别的改装占满（它自己现在装着的那件也算）。
  const fits = (m: Item) =>
    items.filter((w) => {
      const profile = weaponOf(w);
      if (!profile || holder(w) !== holder(m) || profile.attack.type !== modOf(m)?.weaponType) return false;
      const used = mods.filter((x) => x !== m && mountedOn(x) === w).length;
      return used < slotsOf(w);
    });
  // 同一件武器不能装两件特性一样的改装（服务器也这样校验）。
  const clash = (m: Item, w: Item) => mods.some((x) => x !== m && mountedOn(x) === w && modOf(x)?.traits?.some((t) => modOf(m)?.traits?.includes(t)));
  /** 把一件交给谁带。武器连着装好的改装一起过去；奖励改装不能转交，那个人槽位少装不下的，留在原来那人手里。 */
  const hand = (id: string, heroId: string): LoadoutDraft => {
    const w = byId.get(id);
    const room = (weaponOf(w)?.modificationSlots ?? 0) + extraSlots(heroId);
    const along = weaponOf(w) ? mods.filter((m) => mountedOn(m) === w && m.transferable).slice(0, room) : [];
    const to = { ...draft.to, [id]: heroId, ...Object.fromEntries(along.map((m) => [m.ownedCardId, heroId])) };
    return { ...draft, to, left: draft.left.filter((x) => x !== id) };
  };
  /**
   * 这名英雄每类带了几件、哪几件挤在超了的类别或同一组里、最少还要少带几件。
   * 同一限制组每人只能带 1 件；一件可能同时占着类别和组，放下它两边都松，所以先数这样的。
   */
  const load = (heroId: string) => {
    const mine = items.filter((i) => holder(i) === heroId && carried(i.ownedCardId));
    const pressing = (list: Item[]) => (i: Item) =>
      Number(Boolean(i.itemCategory) && list.filter((x) => x.itemCategory === i.itemCategory).length > loadout.limits[i.itemCategory!]) +
      Number(Boolean(i.itemLimitGroup) && list.filter((x) => x.itemLimitGroup === i.itemLimitGroup).length > 1);
    const press = pressing(mine);
    let rest = mine;
    for (;;) {
      const now = pressing(rest);
      const worst = rest.reduce<Item | null>((m, i) => (now(i) > (m ? now(m) : 0) ? i : m), null);
      if (!worst) break;
      rest = rest.filter((i) => i !== worst);
    }
    const count = Object.fromEntries(CATEGORIES.map((c) => [c, mine.filter((i) => i.itemCategory === c).length])) as Record<ItemCategory, number>;
    return { count, crowd: mine.filter(press).map((i) => i.ownedCardId), over: mine.length - rest.length };
  };
  return { loadout, draft, items, mods, holder, mountedOn, withWeapon, carried, fits, clash, extraSlots, slotsOf, hand, load, next: dirty ? next : null };
}

/**
 * 关前整理物品（#245）：英雄方开任务前，把物品在英雄之间转交，选这一关带哪些。
 * 一名英雄一列，列头写各类“已带/上限”，超了标红；每件物品左边勾带不带，点名字看牌，右边交给别人（奖励牌不能转交）。
 * 同一限制组（#553）每人最多带 1 件：组没有名字，一名英雄手里有两件以上同组物品时才在列头用物品名列出这一组。
 * 本关必带的物品（#545）勾着不能取消，也不能转交；服务器照样校验。
 * 改装（#274）在自己那一行点装在哪件武器上：只列同一名英雄手里、类型对得上、还有空槽、特性不重复的武器。
 * 能装却没装的标出来，这一栏也自己展开：散着的改装带上桌也没用。
 * 武器转交或留下，装在上面的改装跟着拆开或留下。
 */
export function LoadoutPanel(props: {
  edit: ReturnType<typeof editLoadout>;
  heroes: CampaignHero[];
  cards: CardIndex;
  busy: boolean;
  onChange: (draft: LoadoutDraft | null) => void;
  onSave: (plan: MissionLoadout) => void;
}) {
  const { edit, heroes, cards, busy, onChange, onSave } = props;
  const { loadout, draft, items, mods, holder, mountedOn, withWeapon, carried, extraSlots, slotsOf, next } = edit;
  // 特性重复的装不上去（服务器同样拦），不摆出来。
  const fits = (m: (typeof mods)[number]) => edit.fits(m).filter((w) => !edit.clash(m, w));
  const { look, layer } = useCardLook("p2");
  const plan = loadout.plan;
  // 上一关主动留下的（#678）：玩家点了才把“留下”换成那一份，转交和改装不动；和现在留的一样就不给按钮。
  const last = (loadout.lastLeftBehindCardIds ?? []).filter((id) => items.some((i) => i.ownedCardId === id));
  const sameAsLast = last.length === draft.left.length && last.every((id) => draft.left.includes(id));
  const useLast = last.length > 0 && !sameAsLast ? () => onChange({ ...draft, left: last }) : null;
  const mount = (id: string, weaponId: string) => onChange({ ...draft, attach: { ...draft.attach, [id]: weaponId } });
  const give = (id: string, heroId: string) => onChange({ ...draft, to: { ...draft.to, [id]: heroId } });
  const toggle = (id: string) => onChange({ ...draft, left: draft.left.includes(id) ? draft.left.filter((x) => x !== id) : [...draft.left, id] });
  const name = (heroId: string) => {
    const h = heroes.find((x) => x.id === heroId);
    return h ? heroName(h) : heroId;
  };
  // 谁带多了：超了的方案开不了任务，这一栏得自己展开，不等点“开始任务”被拒才知道。
  const tooMany = heroes.filter((h) => edit.load(h.id).over > 0);
  // 展开过就一直开着，改到不超了也不能当着人的面收起来；玩家自己收起的不再撑开。
  const loose = mods.filter((m) => carried(m.ownedCardId) && !mountedOn(m) && fits(m).length > 0);
  const want = Boolean(plan) || tooMany.length > 0 || loose.length > 0;
  const [opened, setOpened] = useState(want);
  if (want && !opened) setOpened(true);
  if (items.length === 0) return null;
  return (
    <details className="prep-panel prep-loadout" open={opened || undefined}>
      <summary>
        <h3>关前整理物品</h3>
        {tooMany.length > 0 && <small className="over">{tooMany.map(heroName).join("、")}带多了</small>}
        {loose.length > 0 && <small className="loose">{loose.length} 件改装没装</small>}
        {plan && !next && <small>开任务时按已存的方案</small>}
      </summary>
      <div className="ld-heroes" inert={busy}>
        {heroes.map((h) => {
          const mine = items.filter((i) => holder(i) === h.id);
          return (
            <section key={h.id} className="ld-hero">
              <header>
                <h4>{heroName(h)}</h4>
                <span className="ld-limits">
                  {CATEGORIES.map((c) => {
                    const n = mine.filter((i) => i.itemCategory === c && carried(i.ownedCardId)).length;
                    const limit = loadout.limits[c];
                    return (
                      <span key={c} className={n > limit ? "over" : undefined}>
                        {CATEGORY_NAME[c]} {n}/{limit}
                      </span>
                    );
                  })}
                  {[...new Set(mine.flatMap((i) => (i.itemLimitGroup ? [i.itemLimitGroup] : [])))].map((g) => {
                    const group = mine.filter((i) => i.itemLimitGroup === g);
                    if (group.length < 2) return null;
                    const n = group.filter((i) => carried(i.ownedCardId)).length;
                    return (
                      <span key={g} className={n > 1 ? "over" : undefined} title="同组每人最多带 1 件">
                        {group.map((i) => cardName(cards, i.card.cardDefId)).join("／")} {n}/1
                      </span>
                    );
                  })}
                </span>
              </header>
              <ul>
                {mine.map((i) => {
                  const others = heroes.filter((x) => x.id !== h.id);
                  const must = Boolean(i.requiredForMission);
                  const lock = must ? "本关必须由这名英雄带上" : i.transferable ? undefined : "奖励牌不能转交";
                  const card = cards.get(i.card.cardDefId);
                  const slots = card?.weapon ? slotsOf(i) : 0;
                  const mod = card?.modification;
                  const on = mod ? mountedOn(i) : undefined;
                  const options = mod ? fits(i) : [];
                  const follow = !withWeapon(i);
                  return (
                    <li key={i.ownedCardId} className={!carried(i.ownedCardId) ? "left" : loose.includes(i) ? "loose" : undefined}>
                      <label title={must ? "本关必带" : follow ? "装着它的武器留下了，改装也留在存档里" : carried(i.ownedCardId) ? "这一关带上" : "留在存档里，这一关不上桌"}>
                        <input type="checkbox" aria-label={`带上${cardName(cards, i.card.cardDefId)}`} checked={carried(i.ownedCardId)} disabled={follow || must} onChange={() => toggle(i.ownedCardId)} />
                      </label>
                      <button className="prep-look" {...look(i.ownedCardId, card)}>
                        {cardName(cards, i.card.cardDefId)}
                      </button>
                      {i.itemCategory && <small>{CATEGORY_NAME[i.itemCategory]}</small>}
                      {must && <small className="ld-must">必带</small>}
                      {slots > 0 && (
                        <small title={extraSlots(h.id) > 0 ? `其中 ${extraSlots(h.id)} 个槽来自${heroName(h)}持有的牌` : undefined}>
                          改装 {mods.filter((m) => mountedOn(m) === i).length}/{slots}
                        </small>
                      )}
                      {mod &&
                        (options.length > 0 ? (
                          <span className="ld-mount">
                            装在
                            {options.map((w) => (
                              <button key={w.ownedCardId} aria-pressed={on === w} title={on === w ? "再点一下拆下来" : undefined} onClick={() => mount(i.ownedCardId, on === w ? "" : w.ownedCardId)}>
                                {cardName(cards, w.card.cardDefId)}
                              </button>
                            ))}
                          </span>
                        ) : (
                          <small>没有能装的{mod.weaponType === "melee" ? "近战" : "远程"}武器</small>
                        ))}
                      {i.from !== h.id && <small className="ld-from">来自{name(i.from)}</small>}
                      <span className="spacer" />
                      {others.length === 1 ? (
                        <button className="ghost" disabled={Boolean(lock)} title={lock} onClick={() => give(i.ownedCardId, others[0].id)}>
                          给{heroName(others[0])}
                        </button>
                      ) : (
                        <select value="" disabled={Boolean(lock)} title={lock} aria-label="转交" onChange={(e) => e.target.value && give(i.ownedCardId, e.target.value)}>
                          <option value="" disabled>
                            转交
                          </option>
                          {others.map((x) => (
                            <option key={x.id} value={x.id}>
                              给{heroName(x)}
                            </option>
                          ))}
                        </select>
                      )}
                    </li>
                  );
                })}
              </ul>
            </section>
          );
        })}
      </div>
      <footer>
        {useLast && (
          <button className="ghost" disabled={busy} title="把上一关留在存档里的物品这一关也留下，再按需要改" onClick={useLast}>
            沿用上次留存
          </button>
        )}
        {next ? (
          <>
            <button className="ghost" disabled={busy} onClick={() => onChange(null)}>
              还原
            </button>
            <button className="primary" disabled={busy} onClick={() => onSave(next)}>
              保存方案
            </button>
          </>
        ) : (
          plan && (
            <button className="ghost" disabled={busy} title="回到各自现在的持有，全部带上" onClick={() => onSave({ transfers: [], leftBehindCardIds: [] })}>
              清除方案
            </button>
          )
        )}
      </footer>
      {layer}
    </details>
  );
}

type Fix = { values: Record<string, number>; base: Record<string, number>; add: { cardDefId: string; heroId: string | null }[]; remove: string[]; reason: string };
const slot = (resource: Resource, heroId: string | null) => `${resource}:${heroId ?? ""}`;
export type AdjustBody = { reason: string; values?: { resource: Resource; heroId?: string; value: number }[]; addCards?: { cardDefId: string; heroId?: string }[]; removeCardIds?: string[] };

/**
 * 一方持有的东西：余额和牌，英雄方按团队、各英雄分组。
 * 自己这一方能手动修正（整备接口 /adjust，一笔提交）。出售在整备台上，按规则的先后排在升级和购买之间。
 * 修正是草稿：提交失败（比如存档刚被改过）草稿留着，余额旁边标出现在存的数。
 */
export function Holdings(props: {
  seat: Seat;
  side: CampaignSide;
  owned: OwnedCard[];
  heroes: CampaignHero[];
  config: StoryPreparation;
  cards: CardIndex;
  editable: boolean;
  busy: boolean;
  onAdjust: (body: AdjustBody) => Promise<boolean>;
  /** 英雄方的改装各装在哪，写在牌名后面。 */
  mounts: Mount[];
  /** 已确认加入任务的议程牌（story.resolvedAgendaCardIds）。 */
  resolved?: string[] | null;
  /** 给任务型议程“加入任务”：只有指挥官方、没有进行中的任务时给。 */
  onResolve?: (ownedCardId: string) => void;
}) {
  const { seat, side, owned, heroes, config, cards, editable, busy, onAdjust, mounts, resolved, onResolve } = props;
  const [fix, setFix] = useState<Fix | null>(null);
  const { look, layer } = useCardLook(seat);
  const [adding, setAdding] = useState<{ cardDefId: string; heroId: string | null }>({ cardDefId: "", heroId: null });

  type Group = { key: string; title: string | null; wallets: Resource[]; heroId: string | null; cards: OwnedCard[] };
  const mine = owned.filter((o) => o.seat === seat);
  const groups: Group[] =
    seat === "p2"
      ? [
          { key: "team", title: null, wallets: ["credits"], heroId: null, cards: mine.filter((o) => !o.heroId) },
          ...heroes.map((h) => ({ key: h.id, title: heroName(h), wallets: ["xp"] as Resource[], heroId: h.id, cards: mine.filter((o) => o.heroId === h.id) })),
        ]
      : [{ key: "team", title: null, wallets: ["xp", "influence"], heroId: null, cards: mine }];
  // 英雄被移出战役等情况下 heroId 对不上的牌，放进团队组，不丢。
  const known = new Set(heroes.map((h) => h.id));
  for (const o of mine) if (seat === "p2" && o.heroId && !known.has(o.heroId)) groups[0].cards.push(o);

  const open = () => {
    const base: Record<string, number> = {};
    for (const g of groups) for (const r of g.wallets) base[slot(r, g.heroId)] = balance(side, r, g.heroId);
    setFix({ values: { ...base }, base, add: [], remove: [], reason: "" });
    setAdding({ cardDefId: "", heroId: null });
  };
  const save = async () => {
    if (!fix) return;
    const body: AdjustBody = { reason: fix.reason.trim() };
    const values = groups.flatMap((g) =>
      g.wallets
        .filter((r) => fix.values[slot(r, g.heroId)] !== fix.base[slot(r, g.heroId)])
        .map((r) => ({ resource: r, value: fix.values[slot(r, g.heroId)], ...(g.heroId ? { heroId: g.heroId } : {}) })),
    );
    if (values.length) body.values = values;
    if (fix.add.length) body.addCards = fix.add.map((a) => ({ cardDefId: a.cardDefId, ...(a.heroId ? { heroId: a.heroId } : {}) }));
    if (fix.remove.length) body.removeCardIds = fix.remove;
    if (!body.values && !body.addCards && !body.removeCardIds) return setFix(null);
    if (await onAdjust(body)) setFix(null);
  };

  // 手动加牌的候选：和后端的归属检查同一口径，能归这一方的卡；英雄职业牌只能给对应的英雄。
  const inDeck = (id: string, kinds: PreparationDeck["kind"][]) => config.decks.some((d) => kinds.includes(d.kind) && d.cardIds.includes(id));
  const candidates = [...cards.values()].filter(
    (c) =>
      (!c.side || c.side === seat) &&
      (seat === "p1" ? !inDeck(c.id, ["heroClass", "shop"]) : !c.preparation?.agendaKind && !inDeck(c.id, ["commanderClass", "agenda"])),
  );
  const dirs = [...new Set(candidates.map((c) => c.deck?.trim() || ""))];
  const classHero = (id: string) => {
    const deck = config.decks.find((d) => d.kind === "heroClass" && d.cardIds.includes(id));
    return deck ? (heroes.find((h) => h.unitDefId === deck.unitDefId)?.id ?? null) : undefined;
  };
  const chooseCard = (id: string) => {
    const h = classHero(id);
    setAdding({ cardDefId: id, heroId: h === undefined ? adding.heroId : h });
  };

  return (
    <div className={fix ? "prep-hold fixing" : "prep-hold"}>
      {editable && !fix && (
        <button className="ghost prep-fix" disabled={busy} title="漏记、记错时手动增减持有的牌" onClick={open}>
          修正
        </button>
      )}
      {groups.map((g) => {
        return (
          <section key={g.key} className="prep-hgroup">
            <header>
              {g.title && <h4>{g.title}</h4>}
              {g.wallets.map((r) => {
                const k = slot(r, g.heroId);
                const now = balance(side, r, g.heroId);
                return fix ? (
                  <label key={r} className="prep-wallet">
                    {RESOURCE_NAME[r]}
                    <input className="num" type="number" value={fix.values[k]} onChange={(e) => setFix({ ...fix, values: { ...fix.values, [k]: Number(e.target.value) || 0 } })} />
                    {now !== fix.base[k] && <small className="prep-now">现存 {now}</small>}
                  </label>
                ) : (
                  <span key={r} className="prep-wallet">
                    {RESOURCE_NAME[r]}
                    <b>{now}</b>
                  </span>
                );
              })}
            </header>
            <ul className="prep-owned">
              {g.cards.map((o) => {
                const gone = fix?.remove.includes(o.id);
                // 任务型议程（支线、强制任务）要确认后才进任务流程；确认过的标“已加入”。
                const agendaKind = cards.get(o.cardDefId)?.preparation?.agendaKind;
                const mission = agendaKind === "sideMission" || agendaKind === "forcedMission";
                const joined = mission && Boolean(resolved?.includes(o.id));
                const mount = mounts.find((m) => m.mod.id === o.id);
                return (
                  <li key={o.id} data-at={`own:${o.id} own:${o.cardDefId}`} className={[o.visibility === "owner" ? "secret" : "", gone ? "gone" : "", joined ? "joined" : ""].filter(Boolean).join(" ") || undefined}>
                    <button className="prep-look" {...look(o.id, cards.get(o.cardDefId), o.visibility === "owner" ? "对方看不到这张牌。" : undefined)}>
                      {cardName(cards, o.cardDefId)}
                    </button>
                    {joined && !fix && <small className="prep-joined">已加入</small>}
                    {mount && !fix && <small className={mount.on ? "prep-fit" : "prep-joined"}>{mount.on ? `装在${cardName(cards, mount.on.cardDefId)}` : "没装"}</small>}
                    {mission && !joined && onResolve && !fix && (
                      <button className="prep-sell" disabled={busy} title="旧存档里没登记的任务型议程，补登记进任务流程" onClick={() => onResolve(o.id)}>
                        补登记
                      </button>
                    )}
                    {fix && (
                      <button
                        className="row-remove"
                        title={gone ? "不去掉了" : "从存档里去掉这张"}
                        onClick={() => setFix({ ...fix, remove: gone ? fix.remove.filter((x) => x !== o.id) : [...fix.remove, o.id] })}
                      >
                        {gone ? "↺" : "×"}
                      </button>
                    )}
                  </li>
                );
              })}
              {fix?.add.map((a, i) =>
                (a.heroId ?? null) === g.heroId ? (
                  <li key={`add:${i}`} className="added">
                    <span>{cardName(cards, a.cardDefId)}</span>
                    <button className="row-remove" title="不加了" onClick={() => setFix({ ...fix, add: fix.add.filter((_, j) => j !== i) })}>
                      ×
                    </button>
                  </li>
                ) : null,
              )}
            </ul>
          </section>
        );
      })}
      {fix && (
        <footer className="prep-fixbar">
          <select value={adding.cardDefId} onChange={(e) => chooseCard(e.target.value)}>
            <option value="">加一张牌…</option>
            {dirs.map((dir) => (
              <optgroup key={dir} label={dir || "其他"}>
                {candidates
                  .filter((c) => (c.deck?.trim() || "") === dir)
                  .map((c) => (
                    <option key={c.id} value={c.id}>
                      {zhName(c)}
                    </option>
                  ))}
              </optgroup>
            ))}
          </select>
          {seat === "p2" && (
            <select value={adding.heroId ?? ""} onChange={(e) => setAdding({ ...adding, heroId: e.target.value || null })}>
              <option value="">团队</option>
              {heroes.map((h) => (
                <option key={h.id} value={h.id}>
                  {heroName(h)}
                </option>
              ))}
            </select>
          )}
          <button
            className="ghost"
            disabled={!adding.cardDefId}
            onClick={() => {
              setFix({ ...fix, add: [...fix.add, adding] });
              setAdding({ cardDefId: "", heroId: adding.heroId });
            }}
          >
            加入
          </button>
          <input className="prep-reason" value={fix.reason} maxLength={80} placeholder="为什么改（只有你看得到）" onChange={(e) => setFix({ ...fix, reason: e.target.value })} />
          <button onClick={() => setFix(null)}>取消</button>
          <button className="primary" disabled={busy || !fix.reason.trim()} title={fix.reason.trim() ? undefined : "写一句为什么改"} onClick={() => void save()}>
            保存修正
          </button>
        </footer>
      )}
      {layer}
    </div>
  );
}

// 延后的奖励还带着 chooseHero，但要到下次任务才选人。列表和提交都按这一条判断。
export const needsHero = (g: CardGrant | ResourceGrant) => Boolean(g.chooseHero && !g.deferred);

/**
 * 加余额那一行：有叫法的写在前面（“物资箱 信用点 +100”）。可改金额的项给一个数字框，填非负整数，
 * 按规则算好的数（比如领了几箱乘每箱金额）预填在里面，玩家对照实际情况改。
 */
function resourceLabel(g: ResourceGrant, edited: number | undefined, onChange?: (n: number) => void, perCrate?: number): ReactNode {
  const name = RESOURCE_NAME[g.resource];
  const value = edited ?? g.amount;
  // 补给箱：预填是领到的箱数乘每箱的信用点，写出几箱、每箱多少，对得上桌面上领了几次。
  // 箱数只认服务器给的 crateCount：结算时改过金额，再拿金额除每箱金额就把一箱算成两箱（审计 TAU-052）。旧记录没有箱数就只写金额。
  const crates = g.id === "supply-crates" ? (g.crateCount ?? null) : null;
  const head =
    crates === null
      ? g.label
        ? `${g.label} ${name}`
        : name
      : `${g.label ?? "物资箱"} ${crates} 个${perCrate ? `，每个 ${perCrate} ` : " "}${name}`;
  if (g.deferred) return `${head} +${g.amount}`;
  // 金额和“箱数 × 每箱”对不上，就是结算时手动改过：只读时单独写出改成了多少。
  const adjusted = crates !== null && perCrate !== undefined && value !== crates * perCrate;
  if (!g.editable || !onChange) return adjusted ? `${head}，改为 +${value}` : `${head} +${value}`;
  return (
    <label className="grant-amount">
      {head} +
      <input
        className="num"
        type="number"
        min={0}
        step={1}
        value={edited ?? g.amount}
        title={`按规则算是 ${g.amount}，和实际不符就改`}
        onChange={(e) => onChange(Math.max(0, Math.floor(Number(e.target.value) || 0)))}
      />
    </label>
  );
}

export function GrantList(props: {
  cardGrants: CardGrant[];
  resourceGrants: ResourceGrant[];
  heroes: CampaignHero[] | null;
  cards: CardIndex;
  seatName: (seat: Seat) => string;
  picks: Record<string, string>;
  readOnly?: boolean;
  onPick: (grantId: string, heroId: string) => void;
  /** 改过的金额（只有 editable 的项能改），没改的用预填。 */
  amounts?: Record<string, number>;
  onAmount?: (grantId: string, amount: number) => void;
  /** 故事书配的每个补给箱给多少信用点；有就把补给箱那项写成“几个，每个多少”。 */
  perCrate?: number;
}) {
  const { cardGrants, resourceGrants, heroes, cards, seatName, picks, readOnly, onPick, amounts, onAmount, perCrate } = props;
  const owner = (seat: Seat, heroId?: string | null) => {
    const h = heroId ? heroes?.find((x) => x.id === heroId) : null;
    return h ? heroName(h) : seatName(seat);
  };
  const row = (id: string, seat: Seat, label: ReactNode, choose: boolean | null | undefined, heroId: string | null | undefined, tip?: string, deferred?: boolean | null) => (
    <li key={id} className={deferred ? `${seat} deferred` : seat}>
      <span title={tip}>{label}</span>
      {deferred ? (
        <span className="muted">延后到下次任务</span>
      ) : choose ? (
        heroes ? (
          <span className="prep-to">
            {heroes.map((h) => (
              <button key={h.id} className="prep-hero" aria-pressed={picks[id] === h.id} disabled={readOnly} onClick={() => onPick(id, h.id)}>
                {heroName(h)}
              </button>
            ))}
          </span>
        ) : (
          <span className="muted">…</span>
        )
      ) : (
        <span className="muted">{owner(seat, heroId)}</span>
      )}
    </li>
  );
  // 几张里选一张、还没选定的（#1205）把候选都写出来，这时的 cardDefId 只是第一张候选。
  const grantName = (g: CardGrant) => (g.options ?? [g.cardDefId]).map((id) => cardName(cards, id)).join(" 或 ");
  // 要选人的排前面，去向已定的跟在后面。
  const rows = [
    ...cardGrants.map((g) => ({ g, el: row(g.id, g.seat, g.count > 1 ? `${grantName(g)} ×${g.count}` : grantName(g), g.chooseHero, g.heroId, g.options ? undefined : cardTip(cards, g.cardDefId), g.deferred) })),
    ...resourceGrants.map((g) => ({ g, el: row(g.id, g.seat, resourceLabel(g, amounts?.[g.id], readOnly || !onAmount ? undefined : (n) => onAmount(g.id, n), perCrate), g.chooseHero, g.heroId, undefined, g.deferred) })),
  ].sort((a, b) => Number(needsHero(b.g)) - Number(needsHero(a.g)));
  return <ul className="settle-grants">{rows.map((r) => r.el)}</ul>;
}
