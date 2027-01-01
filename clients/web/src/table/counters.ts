// 掷完以后摆在屏幕上方的那一排标记：电、伤害、防御各几个，哪些被抵掉、花掉、挡掉了。
// 数都来自服务器的逐步明细，没有明细的旧记录用骰卡汇总，再没有就数骰面。这里只决定每个标记从哪颗骰出来、现在亮不亮。

import type { DieFace, Roll, RollDie } from "../api/types";
import { needOf, pierceOf, reckoned } from "./battle";
import { unquoted } from "./attackPlan";
import type { ChoiceOption } from "./choiceDice";

/** die 是从第几颗骰出来的，加成、电买来的是 null。gone 是抵掉了，spent 是花掉的电、被穿透的格挡，due 是排进单子、还没真花的电。 */
export type Counter = { kind: "surge" | "damage" | "block" | "evade" | "dodge"; die: number | null; state: "on" | "gone" | "spent" | "due" };
export type Counters = {
  /** 掷出的距离和要的距离；近战不用比就是 null。 */
  range: { total: number; need: number } | null;
  surge: Counter[];
  damage: Counter[];
  guard: Counter[];
};

type Field = "damage" | "surge" | "accuracy" | "block" | "evade" | "dodge";

/**
 * step 是演到哪了：1 标记刚飞出来，2 抗电抵掉电、穿透抵掉格挡，3 剩下的格挡抵掉伤害（没打中就全灭）。
 * 抵掉的一个对一个：最左边的格挡挡最右边的伤害，依次往里，抗电对电也是。
 * 停下来问人的时候最多到 2：伤害还会变，先不抵。
 * planned 是正在排的单子要花几点：排一项暗几个，拿掉又亮回来。
 */
export function counters(r: Roll, faceOf: (d: RollDie) => DieFace | undefined, step: number, planned = 0): Counters {
  const [s, t] = [r.steps, reckoned(r)];
  const rolled = (k: Field) => r.dice.reduce((n, d) => n + (d.resultRemoved ? 0 : (faceOf(d)?.[k] ?? 0)), 0);
  const added = (k: Field) => (s?.modifiers ?? []).reduce((n, m) => n + (m.field === k ? m.amount : 0), 0);
  const need = needOf(r);
  const accuracy = s?.accuracy.total ?? t?.accuracy ?? rolled("accuracy");
  const evades = Math.max(0, t?.evade ?? rolled("evade") + added("evade"));
  const dodges = Math.max(0, t?.dodge ?? rolled("dodge") + added("dodge"));

  const surge = Math.max(0, s ? s.surge.dice + s.surge.modifiers : (t?.surge ?? rolled("surge")));
  const evaded = Math.min(surge, s?.surge.evaded ?? evades);
  const spent = Math.min(surge - evaded, s?.surge.spent ?? r.modifiers.surgeSpent);
  const due = Math.min(surge - evaded - spent, planned);

  const damage = Math.max(0, s ? s.damage.dice + s.damage.modifiers + s.damage.surge : (t?.damage ?? rolled("damage")));
  const block = Math.max(0, s?.damage.block ?? t?.block ?? rolled("block"));
  const pierced = Math.min(block, pierceOf(r));
  const missed = t?.hit === false;
  const stopped = missed ? 0 : Math.min(damage, block - pierced);

  // 第 i 个标记从哪颗骰出来：照骰面一颗颗数过去，多出来的是加成给的。
  const from = (k: Field) => r.dice.flatMap((d, i) => (d.resultRemoved ? [] : Array<number>(faceOf(d)?.[k] ?? 0).fill(i)));
  const row = (kind: Counter["kind"], n: number, state: (i: number) => Counter["state"]): Counter[] => {
    const dice = from(kind);
    return Array.from({ length: n }, (_, i) => ({ kind, die: dice[i] ?? null, state: state(i) }));
  };
  return {
    range: need === null ? null : { total: accuracy, need },
    // 左边留着能花的，花掉的、抵掉的依次在右边，靠着防御那一头。
    surge: row("surge", surge, (i) => {
      const nth = surge - evaded - i;
      if (nth <= 0) return step >= 2 ? "gone" : "on";
      return nth <= spent ? "spent" : nth <= spent + due ? "due" : "on";
    }),
    damage: row("damage", damage, (i) => (step >= 3 && (missed || i >= damage - stopped) ? "gone" : "on")),
    guard: [
      ...row("dodge", dodges, () => "on"),
      ...row("block", block, (i) => (i >= block - pierced ? (step >= 2 ? "spent" : "on") : step >= 3 && i < stopped ? "gone" : "on")),
      ...row("evade", evades, (i) => (step >= 2 && i < evaded ? "gone" : "on")),
    ],
  };
}

/**
 * 花电的这一项为什么是白花：服务器标了没用的照它说；距离够了还加距离，没有格挡可穿还买穿透。用得上，或者还带着别的好处，就是 null。
 * 旧待选没写只有这两样好处，从文字里认，认不出写的什么都当用得上。
 */
export function idleSurge(o: Pick<ChoiceOption, "label" | "surgeLabel" | "surgeOnly" | "noEffect" | "noEffectReason">, r: Roll): string | null {
  if (o.noEffect && o.noEffectReason) return o.noEffectReason;
  const only = o.surgeLabel ? o.surgeOnly : onlyOf(o.label);
  const need = needOf(r);
  const enough = need === null || (r.steps?.accuracy.total ?? r.tally?.accuracy ?? 0) >= need;
  const bare = Math.max(0, r.steps?.damage.block ?? r.tally?.block ?? 0) <= pierceOf(r);
  const far = need === null ? "不需要距离" : "距离已够";
  if (only === "accuracy") return enough ? far : null;
  if (only === "pierce") return bare ? "没有格挡可穿" : null;
  return only === "accuracyPierce" && enough && bare ? `${far}，也没有格挡可穿` : null;
}

function onlyOf(label: string): ChoiceOption["surgeOnly"] {
  const parts = unquoted(label).replace(/^花 \d+ 点：/, "").replace(/（第 \d+ 项）$/, "").split(/[，、]/).map((x) => (/^\+\d+ ?距离$/.test(x.trim()) ? "accuracy" : /^穿透 ?\d+$/.test(x.trim()) ? "pierce" : null));
  if (parts.includes(null)) return null;
  return new Set(parts).size > 1 ? "accuracyPierce" : parts[0];
}
