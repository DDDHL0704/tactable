// 这一下打成了什么样，画在人物牌边上：实伤溅火星，全挡是一面盾，大防御是白叉，距离不够在出手的那边断线，被效果弄空是断开的环。
// 全照服务器结算好的来，说不清原因的（免伤、换成疲劳）不画。同一拍的声音也在这里定。

import type { Roll } from "../api/types";
import type { Cue } from "../ui/sound";
import { suffered } from "./battle";
import type { Counters } from "./counters";

export type Impact = "spark" | "shield" | "dodge" | "short" | "break";

export function impactOf(r: Roll, c: Counters): Impact | null {
  if (!r.applied || r.tally?.hit == null) return null;
  if (!r.tally.hit) {
    if (r.missReason === "effect") return "break";
    if (r.tally.dodge > 0) return "dodge";
    return c.range && c.range.total < c.range.need ? "short" : null;
  }
  const lost = suffered(r);
  if (lost) return "spark";
  return lost === 0 && r.tally.netDamage === 0 && blocked(c) ? "shield" : null;
}

/** 有盾真挡掉了伤害。 */
export const blocked = (c: Counters) => c.guard.some((x) => x.kind === "block" && x.state === "gone");

/** 抵伤害那一拍响什么、几成响：全挡一整声，挡掉一部分减半。 */
export function guardCue(impact: Impact | null, c: Counters): { cue: Cue; loud: number; /** 要等盾撞上去。 */ touch: boolean } | null {
  if (impact === "shield") return { cue: "block", loud: 1, touch: true };
  if (impact === "spark") return blocked(c) ? { cue: "block", loud: 0.5, touch: true } : null;
  return impact === "dodge" || impact === "short" ? { cue: impact, loud: 1, touch: false } : null;
}

/** 刚花掉的电：花了几点，加到了哪里。不是同一次攻击、没有新花的（放弃、撤销）是 null。 */
export function paidFor(was: Roll, now: Roll): { cost: number; damage: number; pierce: number; range: boolean } | null {
  const [a, b] = [was.steps, now.steps];
  const fresh = was.id === now.id && a && b ? b.surgesSpent.slice(a.surgesSpent.length) : [];
  if (!fresh.length) return null;
  return {
    cost: fresh.reduce((n, s) => n + s.cost, 0),
    damage: Math.max(0, b!.damage.surge - a!.damage.surge),
    pierce: Math.max(0, b!.damage.pierce - a!.damage.pierce),
    range: b!.accuracy.surge > a!.accuracy.surge,
  };
}

/** 一笔：底下垫一道深的，压在什么图上都看得清。ink 是 bridge.css 里的颜色名。 */
const Ink = ({ d, ink, w = 3, className }: { d: string; ink: string; w?: number; className?: string }) => (
  <g className={className}>
    <path d={d} stroke="var(--fx-ink)" strokeWidth={w + 3} />
    <path d={d} stroke={`var(${ink})`} strokeWidth={w} />
  </g>
);

/** 火星往哪边溅（度）、多长；wide 的手机上、牌上盖着印时不画。 */
const RAYS = [
  { turn: -62, len: 11, wide: true },
  { turn: -28, len: 15 },
  { turn: 0, len: 17, wide: true },
  { turn: 28, len: 14 },
  { turn: 62, len: 10, wide: true },
];

/** 框是 48×64，左边贴着牌沿、往右是牌里面；左边那张牌翻过来画。crowded 是牌上还盖着印，让一让。 */
export function ImpactMark({ kind, still, wait, crowded }: { kind: Impact; /** 直接摆着，不动。 */ still: boolean; /** 等多少毫秒再出：盾要等撞上。 */ wait?: number; crowded?: boolean }) {
  // 火星是一下子的事，静着摆没有意思，掉的血已经写着了。
  if (kind === "spark" && still) return null;
  return (
    <svg className={["bt-impact", kind, still && "still", crowded && "crowded"].filter(Boolean).join(" ")} viewBox="0 0 48 64" style={{ ["--wait" as string]: `${wait ?? 0}ms` }} aria-hidden focusable={false}>
      {kind === "spark" && (
        <g transform="translate(5 32)">
          {RAYS.map((x) => (
            <g key={x.turn} transform={`rotate(${x.turn})`} className={x.wide ? "wide" : undefined}>
              <g className="ray">
                <Ink d={`M0 0H${x.len}`} ink="--fx-hot" />
                <path d={`M0 0H${x.len * 0.6}`} stroke="var(--fx-core)" strokeWidth={2} />
              </g>
            </g>
          ))}
          <circle className="core" r={6} fill="var(--fx-core)" stroke="var(--fx-hot)" strokeWidth={2} />
        </g>
      )}
      {kind === "shield" && (
        <>
          <Ink className="plate" d="M8 17 22 12 36 17V31Q36 43 22 51 8 43 8 31Z" ink="--fx-shield" />
          <Ink className="wide chip" d="M3 11 0 7M3 53 0 57" ink="--fx-shield" w={2} />
        </>
      )}
      {kind === "dodge" && (
        <>
          <Ink className="cross" d="M14 24 30 40M30 24 14 40" ink="--fx-lit" w={4} />
          <Ink className="wide up" d="M9 21Q22 10 35 21" ink="--sky" />
          <Ink className="wide down" d="M9 43Q22 54 35 43" ink="--sky" />
        </>
      )}
      {kind === "short" && (
        <>
          <Ink className="near" d="M42 32H25" ink="--fx-miss" />
          <Ink className="far" d="M18 32H11" ink="--fx-miss" />
        </>
      )}
      {kind === "break" && <Ink className="ring" d="M10 25A14 14 0 0 1 34 24M34 40A14 14 0 0 1 10 39" ink="--fx-void" />}
    </svg>
  );
}
