// 战役整备（契约第 12 节）：开局设置、整备时的买卖、两方持有的牌和余额、手动修正、结算时选英雄领奖励。
// 规则判断（牌价、余额够不够、能不能卖）以后端为准，这里只按同样的口径把按钮摆对，后端拒绝时显示原话。

import { useState, type ReactNode } from "react";
import { assetUrl } from "../api/rest";
import type { CampaignSide, CardDef, Resource, Seat } from "../api/types";
import { origName, zhName } from "../table/labels";
import { useArm } from "./StoryParts";
import { sideName, type CampaignHero, type CardGrant, type OwnedCard, type PreparationDeck, type PreparationState, type ResourceGrant, type Storybook, type StoryPreparation } from "./story";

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
function deckTitle(deck: PreparationDeck, decks: PreparationDeck[], cards: CardIndex) {
  const own = deck.nameZh?.trim() || deck.name?.trim();
  if (own) return own;
  const dirs = deck.cardIds.map((id) => cards.get(id)?.deck?.trim()).filter(Boolean);
  const common = dirs.length > 0 && dirs.every((d) => d === dirs[0]) ? dirs[0] : null;
  const shared = common && decks.some((d) => d !== deck && d.kind === deck.kind && d.cardIds.some((id) => cards.get(id)?.deck?.trim() === common));
  return common && !shared ? common : null;
}

/** 英雄方卖牌得多少信用点，和后端同一口径：半价向上取整到倍数，无标价可卖的给固定数；不能卖返回 null。 */
export function sellPrice(card: CardDef | undefined, config: StoryPreparation): number | null {
  if (!card || !config.shop || card.preparation?.agendaKind) return null;
  const shopCard = config.decks.some((d) => d.kind === "shop" && d.cardIds.includes(card.id));
  if (!(card.preparation?.sellable ?? shopCard)) return null;
  if (card.preparation?.sellUnpriced) return config.shop.sellUnpricedFor;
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
  const need = book.preparation?.agenda?.setsToChoose ?? 0;
  const [deck, setDeck] = useState<string | null>(commanders.length === 1 ? commanders[0].id : null);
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
  /** 一个选项：牌堆名，下面列组里的牌；起始牌不标价。 */
  const option = (d: PreparationDeck, on: boolean, click: () => void, disabled = false) => (
    <li key={d.id}>
      <button className="prep-option" aria-pressed={on} disabled={disabled} title={d.id} onClick={click}>
        {deckTitle(d, decks, cards) && <b>{deckTitle(d, decks, cards)}</b>}
        <span className="prep-deckcards">
          {d.cardIds.map((id) => (
            <i key={id} title={cardTip(cards, id)}>
              {cardName(cards, id)}
              {!d.startingCardIds?.includes(id) && <small>{cards.get(id)?.cost ?? "?"}</small>}
            </i>
          ))}
        </span>
      </button>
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
    </section>
  );
}

type Offer = { key: string; title: string; resource: Resource; heroId: string | null; tiers: { tier: string | null; ids: string[] }[]; forHero?: string };

/**
 * 整备进行中自己这一方的买卖台：按钱包分组（每位英雄的经验值、团队信用点；指挥官方的经验值、影响力），
 * 组里列能买的牌和价格。商店物品要指定给哪位英雄。双方各买各的，一方点完成后等另一方。
 */
export function PrepRound(props: {
  book: Storybook;
  prep: PreparationState;
  side: CampaignSide;
  owned: OwnedCard[];
  heroes: CampaignHero[];
  cards: CardIndex;
  you: Seat;
  busy: boolean;
  onBuy: (cardDefId: string, heroId: string | null) => void;
  onUndo: () => void;
  onFinish: () => void;
}) {
  const { book, prep, side, owned, heroes, cards, you, busy, onBuy, onUndo, onFinish } = props;
  const { armed, press } = useArm();
  const [receiver, setReceiver] = useState<string | null>(heroes.length === 1 ? heroes[0].id : null);
  const config = book.preparation!;
  const foe: Seat = you === "p1" ? "p2" : "p1";
  const status = prep.status!;
  if (status[you] === "finished")
    return (
      <section className="prep-panel">
        <p className="prep-wait">
          <span className="cp-live" />
          已完成整备，等{sideName(book, foe)}
        </p>
      </section>
    );

  const avail = new Set(prep.availableCardIds ?? []);
  const inDecks = (id: string, kind: PreparationDeck["kind"]) => config.decks.some((d) => d.kind === kind && d.cardIds.includes(id));
  const offers: Offer[] = [];
  if (you === "p2") {
    for (const h of heroes) {
      const deck = config.decks.find((d) => d.kind === "heroClass" && d.unitDefId === h.unitDefId);
      // availableCardIds 不分英雄，同一张职业牌按英雄自己有没有再筛一遍。
      const ids = (deck?.cardIds ?? []).filter(
        (id) => avail.has(id) && !deck?.startingCardIds?.includes(id) && !owned.some((o) => o.seat === "p2" && o.heroId === h.id && o.cardDefId === id),
      );
      offers.push({ key: `hero:${h.id}`, title: heroName(h), resource: "xp", heroId: h.id, tiers: [{ tier: null, ids }], forHero: h.id });
    }
    const tiers = (prep.shopOffers ?? []).map((o) => ({ tier: o.tier, ids: o.cardDefIds.filter((id) => avail.has(id)) }));
    if (tiers.length) offers.push({ key: "shop", title: "商店", resource: "credits", heroId: null, tiers });
  } else {
    offers.push({ key: "class", title: "职业", resource: "xp", heroId: null, tiers: [{ tier: null, ids: [...avail].filter((id) => inDecks(id, "commanderClass")) }] });
    const agenda = [...avail].filter((id) => inDecks(id, "agenda"));
    if (agenda.length || config.agenda) offers.push({ key: "agenda", title: "议程", resource: "influence", heroId: null, tiers: [{ tier: null, ids: agenda }] });
  }

  // 规则参考手册：先英雄方（p2）整备，再指挥官方（p1）；两方都先买职业牌，再买物品或议程。只提示，不锁按钮。
  const later = you === "p1" && status.p2 !== "finished";
  const order = later
    ? `按规则${sideName(book, "p2")}先整备，等他们完成再买；先买职业牌，再买议程。`
    : you === "p2"
      ? `${sideName(book, "p2")}先整备：先买职业牌，再去商店。`
      : "先买职业牌，再买议程。";

  return (
    <section className={`prep-panel prep-round ${you}`}>
      <header>
        <h3>整备</h3>
        <span className="prep-foe">
          {sideName(book, foe)}
          {status[foe] === "finished" ? "已完成" : "整备中"}
        </span>
        <span className="spacer" />
        <button className="ghost" disabled={busy} title="退回最近一次买、卖或修正" onClick={onUndo}>
          撤销上一笔
        </button>
        <button className="primary" disabled={busy} onClick={() => press("finish", onFinish)}>
          {armed === "finish" ? "再点一次确认" : "完成整备"}
        </button>
      </header>
      <p className={later ? "prep-order wait" : "prep-order"}>{order}</p>
      <div className="prep-offers">
        {offers.map((o) => {
          const wallet = balance(side, o.resource, o.heroId);
          const shop = o.key === "shop";
          return (
            <section key={o.key} className="prep-offer">
              <h4>
                <span>{o.title}</span>
                <b>{wallet}</b>
                <small>{RESOURCE_NAME[o.resource]}</small>
              </h4>
              {shop && heroes.length > 1 && (
                <p className="prep-to">
                  给
                  {heroes.map((h) => (
                    <button key={h.id} className="prep-hero" aria-pressed={receiver === h.id} onClick={() => setReceiver(h.id)}>
                      {heroName(h)}
                    </button>
                  ))}
                </p>
              )}
              {o.tiers.map(
                (t) =>
                  t.ids.length > 0 && (
                    <ul key={t.tier ?? ""} className="prep-cards" data-tier={o.tiers.length > 1 ? t.tier : undefined}>
                      {t.ids.map((id) => {
                        const cost = cards.get(id)?.cost ?? 0;
                        const to = o.forHero ?? receiver;
                        const image = cards.get(id)?.image;
                        // 一张牌一块：牌图（没有图就写牌名）、右上角价格、下面一个“买”；买不起的整块压暗、价格标红。
                        return (
                          <li key={id} className={cost > wallet ? "short" : undefined}>
                            <figure className="prep-art" title={cardTip(cards, id)}>
                              {image ? <img src={assetUrl(image)} alt="" loading="lazy" draggable={false} /> : <span>{cardName(cards, id)}</span>}
                              <b className="prep-cost">{cost}</b>
                            </figure>
                            <span className="prep-name">{cardName(cards, id)}</span>
                            <button disabled={busy || cost > wallet || (shop && !to)} title={shop && !to ? "先选给哪位英雄" : cost > wallet ? `${RESOURCE_NAME[o.resource]}不够` : `花 ${cost} ${RESOURCE_NAME[o.resource]}买下`} onClick={() => onBuy(id, to)}>
                              买
                            </button>
                          </li>
                        );
                      })}
                    </ul>
                  ),
              )}
            </section>
          );
        })}
      </div>
    </section>
  );
}

type Fix = { values: Record<string, number>; base: Record<string, number>; add: { cardDefId: string; heroId: string | null }[]; remove: string[] };
const slot = (resource: Resource, heroId: string | null) => `${resource}:${heroId ?? ""}`;
export type AdjustBody = { values?: { resource: Resource; heroId?: string; value: number }[]; addCards?: { cardDefId: string; heroId?: string }[]; removeCardIds?: string[] };

/**
 * 一方持有的东西：余额和牌，英雄方按团队、各英雄分组。
 * 自己这一方能手动修正（整备接口 /adjust，一笔提交），整备中英雄方的可卖物品旁边有卖的按钮。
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
  selling: boolean;
  busy: boolean;
  onSell: (ownedCardId: string) => void;
  onAdjust: (body: AdjustBody) => Promise<boolean>;
  /** 已确认加入任务的议程牌（story.resolvedAgendaCardIds）。 */
  resolved?: string[] | null;
  /** 给任务型议程“加入任务”：只有指挥官方、没有进行中的任务时给。 */
  onResolve?: (ownedCardId: string) => void;
}) {
  const { seat, side, owned, heroes, config, cards, editable, selling, busy, onSell, onAdjust, resolved, onResolve } = props;
  const [fix, setFix] = useState<Fix | null>(null);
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
    setFix({ values: { ...base }, base, add: [], remove: [] });
    setAdding({ cardDefId: "", heroId: null });
  };
  const save = async () => {
    if (!fix) return;
    const body: AdjustBody = {};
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
                const price = selling && !fix ? sellPrice(cards.get(o.cardDefId), config) : null;
                // 任务型议程（支线、强制任务）要确认后才进任务流程；确认过的标“已加入”。
                const agendaKind = cards.get(o.cardDefId)?.preparation?.agendaKind;
                const mission = agendaKind === "sideMission" || agendaKind === "forcedMission";
                const joined = mission && Boolean(resolved?.includes(o.id));
                return (
                  <li key={o.id} className={[o.visibility === "owner" ? "secret" : "", gone ? "gone" : "", joined ? "joined" : ""].filter(Boolean).join(" ") || undefined}>
                    <span title={[cardTip(cards, o.cardDefId), o.visibility === "owner" ? "对方看不到" : ""].filter(Boolean).join("\n") || undefined}>{cardName(cards, o.cardDefId)}</span>
                    {joined && !fix && <small className="prep-joined">已加入</small>}
                    {mission && !joined && onResolve && !fix && price === null && (
                      <button className="prep-sell" disabled={busy} title="放进接下来可选的任务" onClick={() => onResolve(o.id)}>
                        加入任务
                      </button>
                    )}
                    {price !== null && (
                      <button className="prep-sell" disabled={busy} title={`卖掉，拿回 ${price} 信用点`} onClick={() => onSell(o.id)}>
                        卖 +{price}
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
          <span className="spacer" />
          <button onClick={() => setFix(null)}>取消</button>
          <button className="primary" disabled={busy} onClick={() => void save()}>
            保存修正
          </button>
        </footer>
      )}
    </div>
  );
}

/**
 * 结算时的奖励去向：发牌和加余额逐项列出，去向已定的写给谁，带 chooseHero 的让提交结算的人点一位英雄。
 * picks 是 grantId → heroId。
 */
/**
 * 加余额那一行：有叫法的写在前面（“补给箱 信用点 +100”）。可改金额的项给一个数字框，填非负整数，
 * 按规则算好的数（比如领了几箱乘每箱金额）预填在里面，玩家对照实际情况改。
 */
function resourceLabel(g: ResourceGrant, edited: number | undefined, onChange?: (n: number) => void): ReactNode {
  const name = RESOURCE_NAME[g.resource];
  const head = g.label ? `${g.label} ${name}` : name;
  if (!g.editable || !onChange) return `${head} +${edited ?? g.amount}`;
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
}) {
  const { cardGrants, resourceGrants, heroes, cards, seatName, picks, readOnly, onPick, amounts, onAmount } = props;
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
  // 要选人的排前面，去向已定的跟在后面。
  const rows = [
    ...cardGrants.map((g) => ({ g, el: row(g.id, g.seat, g.count > 1 ? `${cardName(cards, g.cardDefId)} ×${g.count}` : cardName(cards, g.cardDefId), g.chooseHero, g.heroId, cardTip(cards, g.cardDefId), g.deferred) })),
    ...resourceGrants.map((g) => ({ g, el: row(g.id, g.seat, resourceLabel(g, amounts?.[g.id], readOnly || !onAmount ? undefined : (n) => onAmount(g.id, n)), g.chooseHero, g.heroId, undefined, g.deferred) })),
  ].sort((a, b) => Number(!a.g.chooseHero) - Number(!b.g.chooseHero));
  return <ul className="settle-grants">{rows.map((r) => r.el)}</ul>;
}
