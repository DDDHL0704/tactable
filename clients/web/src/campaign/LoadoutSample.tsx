// 关前整理物品的样例（#/fixture/story?s=journey&items=over 或 items=fit）：能勾能转交，不连服务器，存方案不会动。
// “指挥舱”的那一屏在 #/fixture/story?s=prep&step=over 或 step=fit，地址另带 ?pages=bridge；step=pick 是有几关可选、不能直接出发。

import { useState } from "react";
import type { CardDef, ItemCategory } from "../api/types";
import { MuteButton } from "../ui/sound";
import { Loadout } from "./Loadout";
import { cardIndex, editLoadout, LoadoutPanel, type LoadoutDraft } from "./Preparation";
import type { CampaignHero, MissionLoadout, MissionLoadoutView, OwnedCard } from "./story";
import { storyPackage } from "./storyFixture";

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

const arm = (type: "melee" | "ranged", dice: string[], modificationSlots = 0): Partial<CardDef> => ({ itemCategory: "weapon", weapon: { attack: { type, dice }, surges: [{ cost: 1, damage: 1 }], modificationSlots } });
type Gear = { name: string; hero: string; text: string; card: Partial<CardDef>; more?: Partial<MissionLoadoutView["items"][number]> };
/** 码头工多带一件武器，还有一件奖励牌和两件改装；随船医生有一件必带的。 */
const kit: Gear[] = [
  { name: "撬棍", hero: "h1", text: "近战攻击。撬门、撬箱子时多加 1 颗骰子。", card: arm("melee", ["atk-heavy", "atk-precise"], 2) },
  { name: "信号枪", hero: "h1", text: "远程攻击。命中后目标不能隐匿。", card: arm("ranged", ["atk-precise", "atk-precise"], 1) },
  { name: "缆绳钩", hero: "h1", text: "近战攻击。花 1 点电，把目标拉近 1 格。", card: arm("melee", ["atk-heavy"], 1) },
  { name: "油布雨衣", hero: "h1", text: "每个任务一次：重掷一颗防御骰。", card: { itemCategory: "armor" } },
  { name: "领航员的旧怀表", hero: "h1", text: "每个任务一次：多拿 2 点移动。", card: { itemCategory: "equipment" }, more: { transferable: false } },
  { name: "旧瞄准镜", hero: "h1", text: "装在远程武器上：加 1 点距离。", card: { modification: { weaponType: "ranged", traits: ["瞄具"] } } },
  { name: "加重钩头", hero: "h1", text: "装在近战武器上：加 1 点伤害。", card: { modification: { weaponType: "melee", traits: ["钩"] } } },
  { name: "药箱", hero: "h2", text: "使用：一名相邻的友方恢复 2 点生命。", card: { itemCategory: "equipment" }, more: { requiredForMission: true } },
  { name: "防毒面具", hero: "h2", text: "不会陷入中毒。", card: { itemCategory: "equipment" } },
];

/** over 是有人带多了；fit 是已经存过一份正好的方案；pick 同 fit，但有几关可去，得先去选。 */
export function LoadoutPageSample({ step }: { step: "over" | "fit" | "pick" }) {
  const [draft, setDraft] = useState<LoadoutDraft | null>(null);
  const [plan, setPlan] = useState<MissionLoadout | null>(step === "over" ? null : { transfers: [], leftBehindCardIds: ["g2"], weaponAttachments: [{ modificationOwnedCardId: "g5", weaponOwnedCardId: "g1" }] });
  const cards = cardIndex(kit.map(({ name, text, card }, i): CardDef => ({ id: `gd${i}`, name, deck: "商店", text, ...card })));
  const owned = kit.map(({ hero }, i): OwnedCard => ({ id: `g${i}`, cardDefId: `gd${i}`, seat: "p2", heroId: hero, source: "purchase", visibility: "all" }));
  const items = kit.map(({ card, more }, i) => ({ ownedCardId: `g${i}`, itemCategory: card.itemCategory, transferable: true, ...more }));
  const edit = editLoadout({ items, plan, limits: { armor: 1, weapon: 2, equipment: 3 }, lastLeftBehindCardIds: ["g2"] }, owned, cards, draft);
  const log = (text: string) => console.info(`样例整理：${text}`);
  return (
    <Loadout
      edit={edit}
      heroes={heroes}
      cards={cards}
      units={[]}
      pkg={{ dice: storyPackage.dice }}
      busy={false}
      tools={<MuteButton />}
      depart={step === "pick" ? null : { name: "雾中货场", go: () => log(`出发 ${JSON.stringify(edit.next)}`) }}
      onChange={setDraft}
      onSave={(next, then) => (setPlan(next), setDraft(null), log(`保存${then ? "并离开" : ""} ${JSON.stringify(next)}`))}
      onDone={() => log("整理好了")}
      onAside={() => log("战役页")}
    />
  );
}
