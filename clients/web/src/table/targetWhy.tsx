// 点了打不了、互动不了的：说一句为什么，差多少、被什么挡着、换到哪儿就行都画在地图上。
// 原因和建议格由服务器算（QueryTargetReason），这里只写成话、画成线。
import type { AttackTarget, Figure, TargetAsk, TargetReason } from "../api/types";
import type { DoorObject } from "./objects";
import { attributeName } from "./labels";
import type { Base } from "./landing";
import { centerOf } from "./moments";
import type { Strike } from "./strikes";

export type Why = TargetAsk & {
  /** 点的时候是哪一步，桌面走了就不再说。 */
  seq: number;
  /** 正在选目标时点的。没在选、只是点了一下敌人的话，照常看它的资料，只在挪一挪就行时才说。 */
  aiming: boolean;
  /** 服务器说其实行，或者答不上来（旧服务器）：照原来的做。 */
  go: () => void;
};

/** 问的还是眼前这件事：桌面没走、还在替它挑目标；只是点了看看的，资料还开着那个敌人。能力选目标的只认那一问：答了、换了下一问就不算。换了人、关了资料，晚到的回音也不算。 */
export const stillAsking = (w: Why, at: { seq: number; actor?: string | null; choice?: string; attack: string | null; interact: string | null; selected: string | null }) =>
  w.seq === at.seq && w.choiceId === at.choice && w.figureId === at.actor && (w.aiming ? at[w.action === "attack" ? "attack" : "interact"] === w.figureId : !at.attack && !at.interact && at.selected === w.target.id);

/** 没在选目标时，跟位置无关的原因不说：他可能只是想看看资料。 */
export const worthSaying = (r: TargetReason, aiming: boolean) => aiming || r.positionRelated || r.code === "protected";

/** name 给看得见的棋子叫什么。 */
export function whyText(r: TargetReason, action: TargetAsk["action"], name: (figureId: string) => string | undefined): string {
  const who = (id?: string | null) => (id ? name(id) : undefined);
  const short = r.missing ? `，还差 ${r.missing}` : "";
  switch (r.code) {
    case "distance":
      // 有的能力只认离得远的：现在的格数比要的还少，就是太近。
      if (r.current != null && r.limit != null && r.current < r.limit) return `太近了，至少要离 ${r.limit} 格`;
      return `够不着${short && `${short} 格`}`;
    case "doorClosed":
      return "隔着关上的门";
    case "sight": {
      const b = r.blocker;
      if (b?.kind === "figure") return `被${who(b.id) ?? "别的棋子"}挡住了`;
      return b?.kind === "wall" ? "隔着墙" : b?.kind === "door" ? "隔着关上的门" : b ? "被地形挡住了" : "看不到";
    }
    case "protected":
      return `有${who(r.protectorId) ?? "别的棋子"}护着`;
    case "action":
      return `行动不够${short}`;
    case "movement":
      return `移动点不够${short}`;
    case "used":
      return `${r.sourceLabel ?? (action === "attack" ? "攻击" : "这个互动")}这次用过了`;
    case "check":
      return `没有${attributeName(r.attribute)}，做不了这个检定`;
    case "waiting":
      return "先选完眼前这一步";
    default:
      return action === "attack" ? "现在打不了它" : "现在不能和它互动";
  }
}

type At = { x: number; y: number };
export type WhyMarks = {
  /** 从正在行动的棋子连到点的那个，差几格写在线上。 */
  line: Strike | null;
  /** 挡在中间的那格，或者那条边（墙、门）。 */
  block: { cells: At[]; edges: string[] };
  /** 换到这里就行，写着花几点。 */
  step: Base | null;
};

export function whyMarks(r: TargetReason, actor: Figure, target: AttackTarget, at: { figures: Figure[]; tokens: (At & { id: string })[]; doors: Pick<DoorObject, "id" | "cx" | "cy" | "edgeIds">[] }): WhyMarks {
  const f = target.kind === "figure" ? at.figures.find((x) => x.id === target.id) : undefined;
  const t = target.kind === "token" ? at.tokens.find((x) => x.id === target.id) : undefined;
  const d = target.kind === "door" ? at.doors.find((x) => x.id === target.id) : undefined;
  const from = centerOf(actor);
  const to = centerOf(f) ?? (t ? ([t.x + 0.5, t.y + 0.5] as [number, number]) : d ? ([d.cx, d.cy] as [number, number]) : null);
  const n = r.nearest;
  const turned = n?.path.some((p) => p.rotate);
  const step = n ? { x: n.x, y: n.y, w: turned ? actor.h : actor.w, h: turned ? actor.w : actor.h, ...(n.cost > 0 ? { note: String(n.cost) } : {}) } : null;
  const gap = r.code === "distance" && r.missing ? `差 ${r.missing} 格` : "";
  // 建议格多半就在这条线上：字让开它，不和格子里的花费叠在一起。线太短让不开就不写，上面那句话里有。
  const clear = (k: number) => !step || !from || !to || Math.abs(from[0] + (to[0] - from[0]) * k - step.x - step.w / 2) > step.w / 2 + 0.7 || Math.abs(from[1] + (to[1] - from[1]) * k - step.y - step.h / 2) > step.h / 2 + 0.25;
  const mid = [0.5, 0.65, 0.35, 0.8, 0.2].find(clear);
  // 位置没关系的（用过了、有人护着）不连线：线说的是“从这里到那里”。
  const line = r.positionRelated && from && to ? { id: `why:${target.id}`, from, to, r: f ? Math.min(f.w, f.h) / 2 : 0.42, by: gap || " ", named: Boolean(gap) && mid !== undefined, mid } : null;
  const b = r.blocker;
  const wall = b?.kind === "figure" ? at.figures.find((x) => x.id === b.id && x.x !== null) : undefined;
  const cells = wall
    ? Array.from({ length: wall.w * wall.h }, (_, i) => ({ x: wall.x! + (i % wall.w), y: wall.y! + Math.floor(i / wall.w) }))
    : b && b.x != null && b.y != null ? [{ x: b.x, y: b.y }] : [];
  const edges = b?.kind === "door" ? (at.doors.find((x) => x.id === b.id)?.edgeIds ?? (b.edgeId ? [b.edgeId] : [])) : b?.edgeId ? [b.edgeId] : [];
  return { line, block: { cells, edges }, step };
}

/** 状态条上那一句，点别处就收。有换过去就行的格子才有按钮；手里点数不够的，按钮写明要先花一个行动。 */
export function WhyAsk({ text, paid, onGo }: { text: string; /** 没有建议格时不传。 */ paid?: boolean; onGo: () => void }) {
  return (
    <span className="hud-spare hud-told" role="status">
      {text}
      {paid !== undefined && (
        <button className="primary" onClick={onGo}>
          {paid ? "先花一个行动移动" : "走过去"}
        </button>
      )}
    </span>
  );
}
