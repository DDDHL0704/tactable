// 选下一关时，每个候选是什么：任务牌的牌面、地点、是谁的个人支线、讲什么、奖励是什么（点开看奖励的牌）。
// 都来自内容包里那张任务牌，牌上印给玩家看的才有；没有对应牌的任务只写名字。

import { assetUrl } from "../api/rest";
import type { CardDef, CardPreparation, Seat, UnitDef } from "../api/types";
import { zhName } from "../table/labels";
import { useCardLook } from "./cardLook";
import type { CardIndex } from "./Preparation";
import { sideName, type Storybook } from "./story";

/**
 * 一关对应的牌、牌上写了什么。rewards 是奖励能翻开看的牌，note 是选它（或不选它）对指挥官方有什么影响。
 * held 是打完这关之前指挥官方一直有的，elsewhere 是打了别的支线指挥官方会得到的：都是带引号的名字，没有就是空的。
 */
export type MissionCard = { def: CardDef; rewards: CardDef[]; note: string | null; held: string; elsewhere: string } & ReturnType<typeof cardBrief>;

/**
 * 书里标了任务牌就用那张；没标的（对方还在挑，或内容包没写），支线和威胁任务看牌堆配置，议程加进来的任务看议程牌自己写的 missionId。
 * agenda 由调用方说：同一关在有的书里是普通任务，在别的书里才是议程，不能见到牌就认。
 * plots 是从哪些牌里找这张议程，选关屏只给已经公开的。
 */
export function missionCard(book: Storybook, missionId: string, agenda: boolean, cards: CardIndex, units: UnitDef[], plots: Iterable<CardDef> = cards.values()): MissionCard | null {
  const name = (list: (CardDef | UnitDef | undefined)[]) => list.flatMap((x) => (x ? `「${zhName(x)}」` : [])).join("");
  const foe = sideName(book, "p1");
  const linked = cards.get(book.missions.find((m) => m.id === missionId)?.cardDefId ?? "");
  if (agenda) {
    const plot = [...plots].find((c) => c.preparation?.missionId === missionId);
    const def = linked ?? plot;
    if (!def) return null;
    const p: Partial<CardPreparation> = plot?.preparation ?? {};
    const villains = p.otherSideMissionVillainUnitDefIds ?? (p.otherSideMissionVillainUnitDefId ? [p.otherSideMissionVillainUnitDefId] : []);
    const elsewhere = name([p.otherSideMissionRewardCardDefId ? cards.get(p.otherSideMissionRewardCardDefId) : undefined, ...villains.map((id) => units.find((u) => u.id === id))]);
    return { def, ...face(def, cards, units), held: "", elsewhere, note: elsewhere ? `先打别的支线，${foe}就得到${elsewhere}` : null };
  }
  const deck = book.preparation?.sideDeck;
  const threat = deck?.threat?.cards.find((c) => c.missionId === missionId);
  const side = threat ?? [...(deck?.personal ?? []), ...(deck?.chosen ?? []), ...(deck?.random ?? [])].find((c) => c.missionId === missionId);
  const def = linked ?? (side && cards.get(side.cardDefId));
  if (!def) return null;
  const held = threat ? name([cards.get(threat.rewardCardDefId)]) : "";
  return { def, ...face(def, cards, units), held, elsewhere: "", note: held ? `打完这关之前，${foe}一直有${held}` : null };
}

/** 牌面上写的，加上奖励的牌。单位看它的部署牌；牌面中文没写奖励时用奖励的名字。 */
function face(def: CardDef, cards: CardIndex, units: UnitDef[]) {
  // 议程牌上的“奖励”是英雄方没去打时给指挥官方的，不能写成这关的奖励。
  if (def.preparation?.missionId) return { ...cardBrief(def), prize: undefined, rewards: [] };
  const card = def.rewardCardDefId ? cards.get(def.rewardCardDefId) : undefined;
  const unit = def.rewardUnitDefId ? units.find((u) => u.id === def.rewardUnitDefId) : undefined;
  const { prize, ...brief } = cardBrief(def);
  const names = [card, unit].flatMap((x) => (x ? `「${zhName(x)}」` : [])).join("");
  return { ...brief, prize: prize ?? (names || undefined), rewards: [card, unit?.cardId ? cards.get(unit.cardId) : undefined].filter((c) => c !== undefined) };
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

/** 一个候选的牌面和几行字，整块指着或点开看大图；奖励有牌的，点奖励看那张牌。 */
export function MissionFace({ id, name, orig, card, look }: { id: string; name: string; orig?: string; card: MissionCard; look: ReturnType<typeof useCardLook>["look"] }) {
  const { def, note, place, hero, prize, rewards, tease } = card;
  const where = [place, hero && `${hero}的个人支线`].filter(Boolean).join("，");
  // 只有一样奖励：整句就是按钮。有两样时先写牌面上的原话，后面各放一个。
  const one = rewards.length === 1;
  return (
    <div className="jr-mission">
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
          {note && <span className="jr-foe">{note}</span>}
        </span>
      </button>
      {prize && (
        <div className="jr-prizes">
          {!one && <span>奖励：{prize}</span>}
          {rewards.map((r) => (
            <button key={r.id} type="button" className="jr-prize" {...look(`prize:${id}:${r.id}`, r)}>
              {r.image && <img src={assetUrl(r.image)} alt="" loading="lazy" draggable={false} />}
              <span>{one ? `奖励：${prize}` : zhName(r)}</span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}

/** 打完一关当场定下一关：每个候选摆出任务牌再选。另一席这时只知道在等，不走这里。 */
export function MissionPicks(props: {
  book: Storybook;
  effect: { prompt: string; options: { id: string; label: string }[] };
  cards: CardIndex;
  units: UnitDef[];
  you: Seat;
  busy: boolean;
  onPick: (optionId: string) => void;
}) {
  const { book, effect, cards, units, you, busy, onPick } = props;
  const { look, layer } = useCardLook(you);
  const missions = effect.options.filter((o) => o.id.startsWith("mission:"));
  const rest = effect.options.filter((o) => !missions.includes(o));
  return (
    <section className="prep-effect">
      <h4>{effect.prompt}</h4>
      <ul className="jr-choices faced">
        {missions.map((o) => {
          const id = o.id.slice(8);
          const card = missionCard(book, id, false, cards, units);
          return (
            <li key={o.id} className={card ? "jr-choice faced" : "jr-choice"}>
              {card ? <MissionFace id={id} name={o.label} card={card} look={look} /> : <span className="jr-name">{o.label}</span>}
              <span className="jr-act">
                <button className="story-go" disabled={busy} onClick={() => onPick(o.id)}>
                  选这个
                </button>
              </span>
            </li>
          );
        })}
      </ul>
      {rest.length > 0 && (
        <p className="prep-effect-acts">
          {rest.map((o) => (
            <button key={o.id} className="ghost" disabled={busy} onClick={() => onPick(o.id)}>
              {o.label}
            </button>
          ))}
        </p>
      )}
      {layer}
    </section>
  );
}
