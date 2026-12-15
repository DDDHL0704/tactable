// 单位数值的几块小件：棋子详情、部署组卡和建战役选英雄共用。

import type { ContentPackage, UnitDef } from "../api/types";
import { ATTRIBUTE_NAMES, zhName } from "./labels";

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
 */
export function UnitStats({ unit, pkg, health = true, hp, speed }: { unit: UnitDef; pkg: ContentPackage; health?: boolean; hp?: number; speed?: number }) {
  const changed = speed != null && speed !== unit.speed;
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
      <span>
        <small>{unit.attack.type === "melee" ? "近战攻击骰" : "远程攻击骰"}</small>
        <DiceRow pkg={pkg} ids={unit.attack.dice} />
      </span>
      <span>
        <small>防御骰</small>
        <DiceRow pkg={pkg} ids={unit.defense} />
      </span>
    </div>
  );
}
