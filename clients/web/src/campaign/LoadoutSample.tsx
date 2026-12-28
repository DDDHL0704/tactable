// 关前整理物品的样例（#/fixture/story?s=journey&items=over 或 items=fit）：能勾能转交，不连服务器，存方案不会动。

import { useState } from "react";
import type { CardDef, ItemCategory } from "../api/types";
import { cardIndex, editLoadout, LoadoutPanel, type LoadoutDraft } from "./Preparation";
import type { CampaignHero, OwnedCard } from "./story";

const heroes: CampaignHero[] = [
  { id: "h1", unitDefId: "h-docker", name: "码头工" },
  { id: "h2", unitDefId: "h-medic", name: "随船医生" },
];
/** 名字、类别、在谁手里。码头工有三件武器，每人最多带两件。 */
const goods: [string, ItemCategory, string][] = [
  ["撬棍", "weapon", "h1"],
  ["信号枪", "weapon", "h1"],
  ["缆绳钩", "weapon", "h1"],
  ["油布雨衣", "armor", "h1"],
  ["药箱", "equipment", "h2"],
];

export function LoadoutSample(props: { over: boolean }) {
  const [draft, setDraft] = useState<LoadoutDraft | null>(null);
  const mine = props.over ? goods : goods.slice(1);
  const cards = cardIndex(mine.map(([name], i): CardDef => ({ id: `ld${i}`, name, deck: "商店" })));
  const owned = mine.map(([, , heroId], i): OwnedCard => ({ id: `lo${i}`, cardDefId: `ld${i}`, seat: "p2", heroId, source: "purchase", visibility: "all" }));
  const items = mine.map(([, itemCategory], i) => ({ ownedCardId: `lo${i}`, itemCategory, transferable: true }));
  const edit = editLoadout({ items, plan: null, limits: { armor: 1, weapon: 2, equipment: 3 } }, owned, cards, draft);
  return (
    <div className="campaign-page">
      <LoadoutPanel edit={edit} heroes={heroes} cards={cards} busy={false} onChange={setDraft} onSave={() => {}} />
    </div>
  );
}
