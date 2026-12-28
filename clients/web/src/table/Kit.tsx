// 状态条上常驻的一行：自己正在行动的棋子有哪些能力、各要付什么，攻击能用哪些涌动。全文在详情里，点这一行打开。

import type { ContentPackage, TableView } from "../api/types";
import { surgeText } from "./labels";
import { DiceRow, SurgeIcon } from "./UnitStats";
import { surgeSets, type Face } from "./weapons";

export type Ability = { name: string; cost: string; text: string };

/**
 * 牌面文字一行一条能力，写成“名字：说明”；没有名字的行（特性、数值）不列。
 * 代价照说明里印的取：“【特殊行动】”开头的花 1 个行动，“受到 N【疲劳】”是自己付的；“使目标受到”“它受到”不算。
 */
export function abilitiesOf(face: Face): Ability[] {
  return (face.textZh ?? "").split(/\n+/).flatMap((line) => {
    const m = /^([^：。，]{1,14})：(.+)$/.exec(line.trim());
    if (!m) return [];
    const strain = /(?:^|[，。：】]|可以?|你)受到 ?(\d+)【疲劳】/.exec(m[2]);
    const cost = [m[2].startsWith("【特殊行动】") && "1 行动", strain && `${strain[1]} 疲劳`].filter(Boolean).join("、");
    return [{ name: m[1], cost, text: line.trim() }];
  });
}

/** stats：英雄卡上已经常驻速度和武器，只有部署卡的单位要在这里写。 */
export function Kit({ face, view, pkg, stats, speed, onOpen }: { face: Face; view: TableView; pkg: ContentPackage; stats: boolean; speed?: number | null; onOpen: () => void }) {
  // 现在就能主动用的，服务器给了按钮，名字和费用都在按钮上，这里不重复。
  const ready = (view.action?.available ?? []).filter((o) => o.type === "effect.activate").map((o) => o.label);
  const abilities = abilitiesOf(face).filter((a) => !ready.some((label) => label.includes(a.name)));
  const surges = surgeSets(face);
  if (!stats && !abilities.length && !surges.length) return null;
  return (
    <button className="hud-kit" onClick={onOpen}>
      {stats && (
        <>
          <span>
            速度 <b>{speed ?? face.speed}</b>
          </span>
          <span>
            {face.attack.type === "melee" ? "近战" : "远程"} <DiceRow pkg={pkg} ids={face.attack.dice} />
          </span>
        </>
      )}
      {abilities.map((a) => (
        <span key={a.name} title={a.text}>
          <b>{a.name}</b>
          {a.cost && ` ${a.cost}`}
        </span>
      ))}
      {surges.map((set) =>
        set.surges.map((s, i) => (
          <span key={`${set.id}:${i}`} title={set.from}>
            <b className="s-surge">
              <SurgeIcon />
              {s.cost}
            </b>
            {/* 部署卡上的原文带方括号和句号，和英雄的写法统一。 */}
            {surgeText(s, pkg.conditions).replace(/[【】]|。$/g, "")}
          </span>
        )),
      )}
    </button>
  );
}
