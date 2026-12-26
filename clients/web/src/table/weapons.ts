// 战役里改装牌装在哪件武器上：按存档里的持有编号配对（改装的 attachedToOwnedCardId 对武器的 ownedCardId），
// 不按牌名和房间里的牌编号，带两把同名武器也分得清。只在同一区里找，被弃掉、挪走的不算。

import type { CardDef, CardInstance, Zone } from "../api/types";
import { zhName } from "./labels";

/** 选武器时按钮上的字：武器名后面带上它装着的改装，没装就只有武器名。weaponCardId 是房间里的武器牌编号。 */
export function weaponLabel(label: string, zones: Zone[], cards: CardDef[], weaponCardId: string): string {
  const row = zones.find((z) => z.cards.some((c) => c.id === weaponCardId))?.cards ?? [];
  const owned = row.find((c) => c.id === weaponCardId)?.ownedCardId;
  if (!owned) return label;
  const mods = row.filter((c) => c.attachedToOwnedCardId === owned).flatMap((c) => cards.find((d) => d.id === c.defId) ?? []);
  return mods.length ? `${label}（${mods.map((d) => zhName(d)).join("、")}）` : label;
}

/** 改装牌装在哪件武器上（武器牌名）；不是改装、或者那件武器不在这一排里就是 null。 */
export function weaponOf(row: CardInstance[], defs: Map<string, CardDef>, card: CardInstance): string | null {
  if (!card.attachedToOwnedCardId) return null;
  const def = defs.get(row.find((c) => c.ownedCardId === card.attachedToOwnedCardId)?.defId ?? "");
  return def ? zhName(def) : null;
}
