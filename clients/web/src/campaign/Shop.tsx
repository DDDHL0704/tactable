// 买卖屏：左边选给谁，中间挑货，底座上的键才成交；底座里是这个人身上的东西，点一件就能卖。
// 指挥官方这一步买的是议程，用同一屏：花影响力，没有给谁，也不能卖。
// 能不能买卖以服务器为准，价钱照 shopPrice、sellPrice 的口径写在键上；服务器拒绝时照常显示原话。

import { useCallback, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import type { CardDef, ContentPackage, Seat } from "../api/types";
import { surgeText, zhName } from "../table/labels";
import { SurgeIcon } from "../table/UnitStats";
import { BigCard, CardRack, Specs } from "./CardRack";
import { CardTrips } from "./CardTrips";
import { PageKey, PageShell } from "./PageShell";
import { OwnCards, WhoPanel, type Who } from "./PrepParts";
import { balance, CATEGORY_NAME, deckTitle, EffectChoice, heroName, sellPrice, type PrepRound } from "./Preparation";
import { shopGoods, type Good } from "./shopPrice";
import { useArm } from "./StoryParts";
import type { OwnedCard, PreparationState } from "./story";
import "./bridge-prep.css";

/** 这会儿该不该摆买卖屏：轮到自己，升级那一步已经过了。 */
export const shopOpen = (prep: PreparationState | null, you: Seat | null) => Boolean(you && prep?.status?.[you] === "inProgress" && !prep.classUpgradePending);

const TEAM = "team";

type Look = Pick<ContentPackage, "dice" | "conditions">;

type Props = Omit<Parameters<typeof PrepRound>[0], "discounted" | "onFinishClass"> & {
  /** 画骰子用。 */
  pkg: Look | null;
  error?: string | null;
  tools?: ReactNode;
  onAside: () => void;
};

export function Shop({ book, prep, side, owned, heroes, cards, units, you, busy, agenda, effect, sellBlock, mounts, onMount, pkg, error, tools, onEffect, onBuy, onSell, onAgenda, onUndo, onFinish, onAside }: Props) {
  const { armed, press } = useArm();
  const config = book.preparation!;
  const hero = you === "p2";
  const acting = !prep.choiceRequired;
  const unit = hero ? "信用点" : "影响力";
  const wallet = balance(side, hero ? "credits" : "influence");
  const nameOf = (id: string) => (cards.has(id) ? zhName(cards.get(id)!) : id);

  // 英雄方一档一页货；指挥官方只有抽上来的那几张议程。
  const avail = new Set(prep.availableCardIds ?? []);
  const shelves: { key: string; name: string; list: Good[] }[] = hero
    ? (prep.shopOffers ?? [])
        .filter((t) => t.cardDefIds.length > 0)
        .map((t) => {
          const deck = config.decks.find((d) => d.kind === "shop" && d.tier === t.tier);
          return { key: t.tier, name: (deck && deckTitle(deck, config.decks, cards)) ?? `${t.tier} 档`, list: shopGoods(t.cardDefIds, { cards, wallet, avail, firstOff: prep.firstShopDiscount ?? 0, itemOff: prep.itemDiscount }) };
        })
    : [{ key: "agenda", name: "议程", list: (agenda?.options ?? []).filter((o) => o.id.startsWith("agenda:")).map((o): Good => {
        const id = o.id.slice("agenda:".length);
        const cost = cards.get(id)?.cost ?? 0;
        return cost > wallet ? { id, cost, lack: cost - wallet } : { id, cost, open: true };
      }) }];

  // 左边是给谁：英雄一人一格；放在团队里的东西另占一格，只能看和卖。
  const sellFor = (o: OwnedCard) => (hero ? sellPrice(cards.get(o.cardDefId), config) : null);
  const isItem = (o: OwnedCard) => {
    const c = cards.get(o.cardDefId);
    return Boolean(c?.itemCategory || c?.weapon || c?.modification) || sellFor(o) !== null;
  };
  const items = owned.filter((o) => o.seat === you && (hero ? isItem(o) : Boolean(cards.get(o.cardDefId)?.preparation?.agendaKind)));
  const people: Who[] = hero ? heroes.map((h) => ({ id: h.id, name: heroName(h), image: units.find((u) => u.id === h.unitDefId)?.image, heroId: h.id })) : [{ id: "p1", name: "议程", heroId: null }];
  const holderOf = (o: OwnedCard) => (hero ? (people.find((p) => p.heroId === o.heroId)?.id ?? TEAM) : "p1");
  if (hero && items.some((o) => holderOf(o) === TEAM)) people.push({ id: TEAM, name: "团队物品", heroId: null });
  const [who, setWho] = useState(people[0]?.id ?? "");
  const me = people.find((p) => p.id === who) ?? people[0];
  const own = items.filter((o) => holderOf(o) === me?.id);

  // 选中的是一件货，或者身上的一件东西。买到手、卖掉以后还停在它上面，键按不动：连按两下不会多买一件。
  const [picked, setPicked] = useState<{ id: string; card: string } | null>(null);
  const [tab, setTab] = useState(() => (shelves.find((s) => s.list.some((g) => g.open)) ?? shelves[0])?.key);
  const shelf = shelves.find((s) => s.key === tab) ?? shelves[0];
  const first = shelf && (shelf.list.find((g) => g.open) ?? shelf.list[0]);
  const pick = picked ?? (first ? { id: first.id, card: first.id } : null);
  const good = shelves.flatMap((s) => s.list).find((g) => g.id === pick?.id);
  const mine = good ? undefined : items.find((o) => o.id === pick?.id);
  const def = pick ? cards.get(pick.card) : undefined;
  const label = pick ? nameOf(pick.card) : "";
  const take = useCallback((id: string) => setPicked({ id, card: id }), []);
  const swap = (id: string) => {
    setWho(id);
    // 换了人，刚才点着的是前一个人身上的东西就放下。
    if (mine) setPicked(null);
  };

  const root = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    // 手机上“和身上的比”跟在选中那张后面：先把它滚进来，再保证牌整张看得见。
    if (picked) for (const q of [".rack-more", ".rack li.on, .rack-big.off"]) root.current?.querySelector(q)?.scrollIntoView({ block: "nearest" });
  }, [picked]);

  const sellable = hero && !sellBlock && items.some((o) => sellFor(o) !== null);
  const more = shelves.some((s) => s.list.some((g) => g.open));
  const money = (after: number) => `${unit} ${wallet} → ${after}`;

  // 点着的（或刚买到手的）是一件能装却没装的改装：当场问装在哪把武器上。
  const held = mine ?? (good ? undefined : own.filter((o) => o.cardDefId === pick?.id).at(-1));
  const mount = mounts.find((m) => m.mod.id === held?.id);
  const toMount = mount && !mount.on ? mount.can : [];
  const loose = mounts.filter((m) => !m.on && m.can.length > 0).map((m) => m.mod.id);

  /** 底座中间那个键：买、卖、已经成交，都是它。 */
  const deal: { label: string; note?: string; go?: () => void } = !pick
    ? { label: "没有东西可买" }
    : mine
      ? sellFor(mine) === null
        ? { label: hero ? `${label}不能卖` : "已经买了" }
        : { label: `卖掉${label}`, note: sellBlock ?? money(wallet + sellFor(mine)!), go: sellBlock ? undefined : () => onSell(mine.id) }
      : !good
        ? { label: pick.id !== pick.card ? "已经卖了" : mount?.on ? `已装在${nameOf(mount.on.cardDefId)}` : "已经买了" }
        : hero && !me?.heroId
          ? { label: `买${label}`, note: "先选给谁" }
          : buying(good);

  /** 头一笔买下去就不能再卖：还有能卖的，先说一声，再点一下才成交。换了货、换了人、价钱变了都重新问。 */
  function buying(g: Good) {
    const name = hero ? `买给${me!.name}` : `买下${label}`;
    if (!g.open) return { label: name, note: g.lack ? `差 ${g.lack} ${unit}` : "现在不能买" };
    const pay = () => {
      setPicked({ id: g.id, card: g.id });
      if (hero) onBuy(g.id, me!.heroId);
      else onAgenda(`agenda:${g.id}`);
    };
    const key = `${g.id}/${g.cost}/${me!.id}`;
    if (!sellable) return { label: name, note: money(wallet - g.cost), go: pay };
    return { label: armed === key ? "再点一次" : name, note: armed === key ? "买了以后，这次就不能再卖" : money(wallet - g.cost), go: () => press(key, pay) };
  }

  // 选中的是改装件：谁有武器能装它，谁的头像亮着；装不上的也能买，先放着。
  const fits = good && def?.modification ? (prep.shopModificationTargets?.[good.id] ?? []) : null;
  const worn = good && hero && me?.heroId && pkg ? <Worn good={def} name={me.name} own={own} cards={cards} pkg={pkg} fits={fits?.find((t) => t.heroId === me.heroId)?.weaponOwnedCardIds} /> : null;
  const goods = hero ? (pkg ?? { dice: [], conditions: [] }) : null;
  const ownList = me && <OwnCards who={me} own={own} cards={cards} loose={loose} on={mine?.id ?? (good ? null : (own.filter((o) => o.cardDefId === pick?.id).at(-1)?.id ?? null))} onPick={(o) => setPicked({ id: o.id, card: o.cardDefId })} />;

  return (
    <PageShell
      name="up shop"
      seat={you}
      call={hero ? "轮到你买卖" : "轮到你买议程"}
      act={acting && !more ? `${unit}不够再买了` : null}
      left={
        <button type="button" onClick={onAside}>
          战役
        </button>
      }
      right={tools}
      error={error}
      dock={
        acting && (
          <>
            <PageKey className="up-undo" disabled={busy || prep.canUndo === false} onClick={onUndo}>
              撤销
            </PageKey>
            {me?.heroId && ownList}
            {/* 装在哪和卖掉排在一起，占成交键原来的地方；刚买到手的、现在卖不了的不提卖。名字里的连字符不许折行。 */}
            {toMount.length > 0 ? (
              <div className="up-learn up-mounts">
                {toMount.map((w) => (
                  <PageKey key={w.id} go onClick={() => onMount(held!.id, w.id)}>
                    装在{nameOf(w.cardDefId).replaceAll("-", "\u2011")}
                  </PageKey>
                ))}
                {mine && deal.go && (
                  <PageKey disabled={busy} note={deal.note} onClick={deal.go}>
                    {deal.label}
                  </PageKey>
                )}
              </div>
            ) : (
              <PageKey className="up-learn" go={Boolean(deal.go)} disabled={busy || !deal.go} note={deal.note} onClick={deal.go}>
                {deal.label}
              </PageKey>
            )}
            <PageKey className="up-done" go={!more && !sellable} disabled={busy} note={armed === "finish" ? "这次不能再买卖" : null} onClick={() => press("finish", onFinish)}>
              {armed === "finish" ? "再点一次" : "完成整备"}
            </PageKey>
          </>
        )
      }
    >
      {effect ? (
        <EffectChoice effect={effect} owned={owned} cards={cards} units={units} you={you} busy={busy} onPick={onEffect} />
      ) : (
        me && (
          <div className="up-room" ref={root}>
            <WhoPanel me={me} num={wallet} unit={hero ? "团队信用点" : unit} team={people.map((p) => ({ who: p, can: !fits?.length || fits.some((t) => t.heroId === p.heroId) }))} own={ownList} onWho={swap} />
            <div className="up-shelf">
              {shelves.length > 1 && (
                <nav className="up-tabs">
                  {shelves.map((s) => (
                    <button key={s.key} type="button" aria-pressed={s === shelf} onClick={() => (setTab(s.key), setPicked(null))}>
                      {s.name}
                    </button>
                  ))}
                </nav>
              )}
              {shelf && <CardRack list={shelf.list.map((g) => ({ id: g.id, was: g.was, tag: tagOf(g), open: g.open }))} cards={cards} pick={pick?.id ?? null} view={false} goods={goods} more={worn} onPick={take} />}
            </div>
            {pick && (
              <BigCard key={pick.id} id={pick.card} card={def} off={!shelf?.list.some((g) => g.id === pick.id)} goods={goods}>
                {worn}
              </BigCard>
            )}
          </div>
        )
      )}
      <CardTrips log={prep.log} cards={cards} />
    </PageShell>
  );

  function tagOf(g: Good) {
    return g.lack ? `差 ${g.lack}` : g.gone ? "现在不能买" : hero ? String(g.cost) : `${g.cost} 影响力`;
  }
}

/** 和身上的比：武器比武器，护甲比护甲；改装写能装在哪几件上。 */
function Worn({ good, name, own, cards, pkg, fits }: { good: CardDef | undefined; name: string; own: OwnedCard[]; cards: Map<string, CardDef>; pkg: Look; fits?: string[] }) {
  const mod = good?.modification;
  const kind = good?.itemCategory;
  if (!mod && !kind) return null;
  const same = mod ? own.filter((o) => fits?.includes(o.id)) : own.filter((o) => cards.get(o.cardDefId)?.itemCategory === kind);
  const none = mod ? `${name}没有能装它的武器，买了先放着` : `${name}身上没有${CATEGORY_NAME[kind!]}`;
  return (
    <div className="shop-worn">
      <p>{same.length ? (mod ? "能装在" : `${name}身上的${CATEGORY_NAME[kind!]}`) : none}</p>
      {same.map((o) => {
        const card = cards.get(o.cardDefId);
        return (
          <div key={o.id}>
            <strong>{card ? zhName(card) : o.cardDefId}</strong>
            <Specs card={card} pkg={pkg} />
            {card?.weapon?.surges?.map((s, i) => (
              <span key={i} className="surge">
                <SurgeIcon />
                {s.cost > 1 && s.cost}
                {surgeText(s, pkg.conditions).replace(/[【】]|。$/g, "")}
              </span>
            ))}
          </div>
        );
      })}
    </div>
  );
}
