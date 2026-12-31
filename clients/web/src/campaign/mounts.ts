// 整备时买到改装，当场就能说装在哪把武器上。服务器要等两边都整备完才收装配方案，
// 所以先记在这台电脑上，能存的时候由战役页合进方案。

import type { CardDef } from "../api/types";
import { editLoadout, type LoadoutDraft } from "./Preparation";
import type { MissionLoadoutView, OwnedCard } from "./story";

/** 改装 → 武器，都是持有实例；空串是看过了、先不装。 */
export type Wish = Record<string, string>;

const keyOf = (campaignId: string) => `tactable.mounts:${campaignId}`;
export const readWish = (campaignId: string): Wish => JSON.parse(localStorage.getItem(keyOf(campaignId)) ?? "{}");
export function writeWish(campaignId: string, wish: Wish) {
  if (Object.keys(wish).length) localStorage.setItem(keyOf(campaignId), JSON.stringify(wish));
  else localStorage.removeItem(keyOf(campaignId));
}

/** 一件改装：装在哪把上（on），还能装到哪几把（can），asked 是已经回过“先不装”。 */
export type Mount = { mod: OwnedCard; on: OwnedCard | null; can: OwnedCard[]; asked: boolean };

/** 按现在持有的牌算每件改装能装在哪。能不能装用关前整理的同一套算法，只是整备中还没有服务器给的那份清单。 */
export function mountsOf(owned: OwnedCard[], cards: Map<string, CardDef>, wish: Wish): Mount[] {
  const items = owned.filter((o) => o.seat === "p2" && o.heroId && (cards.get(o.cardDefId)?.weapon || cards.get(o.cardDefId)?.modification)).map((o) => ({ ownedCardId: o.id, transferable: false }));
  const kept = owned.flatMap((o) => (o.attachedToOwnedCardId ? [[o.id, o.attachedToOwnedCardId]] : []));
  const edit = editLoadout({ items, plan: null, limits: { armor: 0, weapon: 0, equipment: 0 } }, owned, cards, { to: {}, left: [], attach: { ...Object.fromEntries(kept), ...wish } });
  return mountList(edit, wish);
}

export const mountList = (edit: ReturnType<typeof editLoadout>, wish: Wish = {}): Mount[] =>
  edit.mods.map((m) => ({
    mod: m.card,
    on: edit.mountedOn(m)?.card ?? null,
    can: edit.fits(m).filter((w) => !edit.clash(m, w)).map((w) => w.card),
    asked: wish[m.ownedCardId] === "",
  }));

/** 能存方案了：把记下的装法合进去。和现在的装法一样就没有要改的。 */
export function withWish(loadout: MissionLoadoutView, owned: OwnedCard[], cards: Map<string, CardDef>, wish: Wish): LoadoutDraft | null {
  const { draft } = editLoadout(loadout, owned, cards, null);
  const merged = { ...draft, attach: { ...draft.attach, ...wish } };
  return editLoadout(loadout, owned, cards, merged).next ? merged : null;
}
