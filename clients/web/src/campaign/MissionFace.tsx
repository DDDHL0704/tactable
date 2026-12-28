// 选下一关时，每个候选是什么：任务牌的牌面、地点、是谁的个人支线、讲什么、奖励是什么。
// 都来自内容包里那张任务牌，牌上印给玩家看的才有；没有对应牌的任务只写名字。

import { assetUrl } from "../api/rest";
import type { CardDef, UnitDef } from "../api/types";
import { zhName } from "../table/labels";
import type { useCardLook } from "./cardLook";
import type { CardIndex } from "./Preparation";
import { sideName, type Storybook } from "./story";

/** 一关对应的牌、牌上写了什么。note 是选它（或不选它）对指挥官方有什么影响。 */
export type MissionCard = { def: CardDef; note: string | null } & ReturnType<typeof cardBrief>;

/**
 * 支线和威胁任务看牌堆配置，议程加进来的任务看议程牌自己写的 missionId。
 * agenda 由调用方说：同一关在有的书里是普通任务，在别的书里才是议程，不能见到牌就认。
 */
export function missionCard(book: Storybook, missionId: string, agenda: boolean, cards: CardIndex, units: UnitDef[]): MissionCard | null {
  const name = (list: (CardDef | UnitDef | undefined)[]) => list.flatMap((x) => (x ? `「${zhName(x)}」` : [])).join("");
  const foe = sideName(book, "p1");
  if (agenda) {
    const def = [...cards.values()].find((c) => c.preparation?.missionId === missionId);
    if (!def) return null;
    const p = def.preparation!;
    const villains = p.otherSideMissionVillainUnitDefIds ?? (p.otherSideMissionVillainUnitDefId ? [p.otherSideMissionVillainUnitDefId] : []);
    const prize = name([p.otherSideMissionRewardCardDefId ? cards.get(p.otherSideMissionRewardCardDefId) : undefined, ...villains.map((id) => units.find((u) => u.id === id))]);
    // 议程牌上的“奖励”是英雄方没去打时给指挥官方的，不能写成这关的奖励。
    return { def, ...cardBrief(def), prize: undefined, note: prize ? `先打别的支线，${foe}就得到${prize}` : null };
  }
  const deck = book.preparation?.sideDeck;
  const threat = deck?.threat?.cards.find((c) => c.missionId === missionId);
  const side = threat ?? [...(deck?.personal ?? []), ...(deck?.chosen ?? []), ...(deck?.random ?? [])].find((c) => c.missionId === missionId);
  const def = side && cards.get(side.cardDefId);
  if (!def) return null;
  const held = threat ? name([cards.get(threat.rewardCardDefId)]) : "";
  return { def, ...cardBrief(def), note: held ? `打完这关之前，${foe}一直有${held}` : null };
}

/**
 * 任务牌的中文分成几块。第一段里“地点　某地。”这样带小标题的行（契约第 12 节）单独取出来，第二段是任务的由头。
 * 小标题认不出来就不写，点开大图看得到全文。
 */
export function cardBrief(def: Pick<CardDef, "textZh">): { place?: string; hero?: string; prize?: string; tease?: string } {
  const [top = "", tease] = (def.textZh ?? "").trim().split(/\n\s*\n/);
  const line = (head: string) => new RegExp(`^${head}\u3000(.+?)。?$`, "m").exec(top)?.[1];
  return { place: line("地点"), hero: line("英雄"), prize: line("奖励"), tease };
}

/** 一个候选的牌面和几行字，整块指着或点开看大图。 */
export function MissionFace({ id, name, orig, card, look }: { id: string; name: string; orig?: string; card: MissionCard; look: ReturnType<typeof useCardLook>["look"] }) {
  const { def, note, place, hero, prize, tease } = card;
  const where = [place, hero && `${hero}的个人支线`].filter(Boolean).join("，");
  return (
    <button type="button" className="jr-look" {...look(`mission:${id}`, def)}>
      {def.image && (
        <span className="sd-face">
          <img src={assetUrl(def.image)} alt="" loading="lazy" draggable={false} />
        </span>
      )}
      <span className="jr-what">
        <span className="jr-name" title={orig}>
          {name}
        </span>
        {where && <span className="jr-where">{where}</span>}
        {tease && <span className="jr-tease">{tease}</span>}
        {prize && <span className="jr-prize">奖励：{prize}</span>}
        {note && <span className="jr-foe">{note}</span>}
      </span>
    </button>
  );
}
