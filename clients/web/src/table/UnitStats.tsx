// 单位数值的几块小件：棋子详情、部署组卡和建战役选英雄共用。

import type { ContentPackage, SurgeOption, UnitDef } from "../api/types";
import { ATTRIBUTE_NAMES, surgeText, zhName } from "./labels";
import { surgeSets, type Face } from "./weapons";

const ATTRIBUTE_ORDER = Object.keys(ATTRIBUTE_NAMES);

/** 英雄的属性检定骰（棋子详情里看）；负伤后传进来的是负伤面的。 */
export function AttributeDice({ attributes, pkg }: { attributes: Record<string, string[]>; pkg: ContentPackage }) {
  const keys = Object.keys(attributes).sort((a, b) => (ATTRIBUTE_ORDER.indexOf(a) + 1 || 99) - (ATTRIBUTE_ORDER.indexOf(b) + 1 || 99));
  return (
    <div className="unit-stats" title="属性检定掷的骰">
      {keys.map((k) => (
        <span key={k}>
          <small>{ATTRIBUTE_NAMES[k] ?? k}</small>
          <DiceRow pkg={pkg} ids={attributes[k]} />
        </span>
      ))}
    </div>
  );
}

/** 一组骰子：每颗一个色块加颜色字（内容包里叫“蓝骰”，这里写“蓝”），新手不用认颜色。 */
function DiceRow({ pkg, ids }: { pkg: ContentPackage; ids: string[] }) {
  if (ids.length === 0) return <span className="dice-row">无</span>;
  return (
    <span className="dice-row">
      {ids.map((id, i) => {
        const d = pkg.dice.find((x) => x.id === id);
        return (
          <i key={i} className="die" title={d ? zhName(d) : id}>
            <b style={{ background: d?.color ?? "#888" }} />
            {d ? zhName(d).replace(/骰$/, "") : id}
          </i>
        );
      })}
    </span>
  );
}

/**
 * 单位的基本数值，每项前面写上名字（生命 5、速度 4、攻击骰 蓝 蓝）：只有图标和数字时新手看不懂。
 * health=false 时不显示生命和耐力：详情里另有可增减的计数。
 * speed 是在场棋子的当前速度（服务器已算好加成），没有就用牌面值。
 * 攻击骰看手上的武器，有两件以上就一件一项、写武器名；没有武器才用单位自己的。
 * unarmed：正在徒手攻击（服务器把攻击叫“徒手攻击”），掷的不是牌面这几颗，就不写攻击骰。
 */
export function UnitStats({ unit, pkg, health = true, hp, speed, unarmed }: { unit: Face; pkg: ContentPackage; health?: boolean; hp?: number; speed?: number; unarmed?: boolean }) {
  const changed = speed != null && speed !== unit.speed;
  const attacks = unit.weapons?.length ? unit.weapons : unarmed ? [] : [{ id: unit.id, name: "", attack: unit.attack }];
  return (
    <div className="unit-stats">
      {health && (
        <span>
          <small>生命</small>
          {hp ?? unit.health}
        </span>
      )}
      {health && unit.strain != null && (
        <span title="能承受的疲劳上限">
          <small>耐力</small>
          {unit.strain}
        </span>
      )}
      <span title={changed ? `每次移动行动能走的格数（牌面 ${unit.speed}，已算上当前加成）` : "每次移动行动能走的格数"}>
        <small>速度</small>
        {speed ?? unit.speed}
      </span>
      {attacks.map(({ id, name, attack }) => {
        const reach = attack.type === "melee" ? "近战" : "远程";
        return (
          <span key={id}>
            <small>{attacks.length > 1 ? `${name} ${reach}` : `${reach}攻击骰`}</small>
            <DiceRow pkg={pkg} ids={attack.dice} />
          </span>
        );
      })}
      <span>
        <small>防御骰</small>
        <DiceRow pkg={pkg} ids={unit.defense} />
      </span>
    </div>
  );
}

/** 单位的卡面牌图（部署卡、英雄面板）：填了 cardId、包里有这张牌的图才有。 */
export function cardImage(unit: UnitDef, pkg: ContentPackage): string | null {
  return (unit.cardId ? pkg.cards.find((c) => c.id === unit.cardId)?.image : null) ?? null;
}

/** 涌动符号，骰卡和单位能力共用。 */
export function SurgeIcon() {
  return (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <path d="M9.5 1 3 9h4l-1 6 6.5-8h-4z" fill="currentColor" />
    </svg>
  );
}

/** 单位的涌动一项项排开：花几个涌动、做什么；有中文时原文放悬停提示。有两件武器时各排一行，前面写武器名。 */
export function UnitSurges({ unit }: { unit: Face }) {
  return surgeSets(unit).map((set) => <SurgeRow key={set.id} from={set.from} surges={set.surges} />);
}

function SurgeRow({ from, surges }: { from?: string; surges: SurgeOption[] }) {
  return (
    <ul className="unit-surges">
      {from && <li className="surge-from">{from}</li>}
      {surges.map((s, i) => (
        <li key={i} title={s.textZh?.trim() && s.text ? s.text : undefined}>
          <b className="s-surge">
            <SurgeIcon />
            {s.cost}
          </b>
          {surgeText(s)}
        </li>
      ))}
    </ul>
  );
}

/** 单位牌上的能力（按行分段）和涌动：棋子详情里一直列着，不用等掷骰才看到涌动。 */
export function UnitAbilities({ unit }: { unit: Face }) {
  const text = unit.textZh?.trim();
  if (!text && surgeSets(unit).length === 0) return null;
  return (
    <div className="unit-text">
      {text?.split(/\n+/).map((p, i) => <p key={i}>{p}</p>)}
      <UnitSurges unit={unit} />
    </div>
  );
}
