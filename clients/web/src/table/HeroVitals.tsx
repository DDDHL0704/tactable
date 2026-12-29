// 英雄卡上常驻的状态：生命、疲劳、速度、经验、身上的状态和手上的武器，不用点开详情。

import type { ContentPackage, Figure } from "../api/types";
import { maxHealth, maxStrain } from "./activation";
import { isLight } from "./DicePanel";
import { conditionTip, markerText, zhName } from "./labels";
import { DiceRow } from "./UnitStats";
import type { Face } from "./weapons";

/** 有上限的一项：名字、现在多少、上限，和一条按比例的条；怎么排（条在字下面还是右边）由样式按地方大小定。 */
function Gauge({ kind, label, now, max, alert, title }: { kind: "hp" | "strain"; label: string; now: number; max: number; alert: boolean; title?: string }) {
  return (
    <span className={alert ? `gauge ${kind} alert` : `gauge ${kind}`} style={{ ["--part" as string]: max > 0 ? Math.min(1, now / max) : 0, ["--max" as string]: max }} title={title}>
      <small>{label}</small>
      <span>
        <b>{now}</b>/{max}
      </span>
      <i />
    </span>
  );
}

export function HeroVitals({ figure: f, face, pkg, xp }: { figure: Figure; face: Face; pkg: ContentPackage; xp?: number }) {
  const max = maxHealth(f, face);
  const hp = Math.max(0, max - f.damage);
  const endurance = maxStrain(f, face);
  const speed = f.speed ?? face.speed;
  return (
    <div className="hero-vitals">
      <Gauge kind="hp" label="生命" now={hp} max={max} alert={hp * 3 <= max} />
      {endurance !== null && <Gauge kind="strain" label="疲劳" now={f.strain} max={endurance} alert={f.strain >= endurance} title={`已受 ${f.strain} 点疲劳，耐力 ${endurance}`} />}
      <span title={speed === face.speed ? undefined : `牌面 ${face.speed}，已算上当前加成`}>
        <small>速度</small>
        <b>{speed}</b>
      </span>
      {xp != null && (
        <span title="还没花掉的经验">
          <small>经验</small>
          <b>{xp}</b>
        </span>
      )}
      {f.conditions.map((id) => {
        const c = pkg.conditions.find((x) => x.id === id);
        return c ? (
          <span key={id} className="cond on" style={{ ["--c" as string]: c.color }} title={conditionTip(c, true)}>
            {zhName(c)}
          </span>
        ) : null;
      })}
      {f.markers?.map((m) => (
        <span key={m.id} className="cond on marker">
          {markerText(m)}
        </span>
      ))}
    </div>
  );
}

/** 部署卡（指挥官方的组、英雄方的盟友）上常驻的一行：走多远、拿什么骰打。 */
export function UnitBasics({ face, pkg }: { face: Face; pkg: ContentPackage }) {
  const attacks = face.weapons?.length ? face.weapons : [{ id: face.id, name: "", attack: face.attack }];
  return (
    <div className="unit-basics">
      <span>
        <small>速度</small>
        {face.speed}
      </span>
      {attacks.map((w) => (
        <span key={w.id} title={`${w.name}${w.attack.type === "melee" ? "近战" : "远程"}攻击骰`}>
          <DiceRow pkg={pkg} ids={w.attack.dice} />
        </span>
      ))}
    </div>
  );
}

/** 手上能用的武器，一件一行，攻击骰画成带颜色字的小方块；没有武器牌时写单位自己的攻击。 */
export function HeroWeapons({ face, pkg }: { face: Face; pkg: ContentPackage }) {
  const held = face.weapons?.length ? face.weapons : [{ id: face.id, name: face.attack.type === "melee" ? "近战" : "远程", attack: face.attack }];
  return (
    <ul className="hero-weapons">
      {held.map((w) => (
        <li key={w.id}>
          <span title={w.name}>{w.name}</span>
          <span className="weapon-dice">
            {w.attack.dice.map((id, i) => {
              const d = pkg.dice.find((x) => x.id === id);
              return (
                <i key={i} className={isLight(d?.color) ? "light" : undefined} style={{ ["--die" as string]: d?.color }} title={d ? zhName(d) : id}>
                  {d ? zhName(d).replace(/骰$/, "") : id}
                </i>
              );
            })}
          </span>
        </li>
      ))}
    </ul>
  );
}
