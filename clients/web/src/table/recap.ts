// 换轮时说清变了什么：威胁加了多少、谁得了分、增援了谁、哪些牌就绪、谁先手。只比前后两份桌面，不推算规则。

import { useRef, useState } from "react";
import type { Owner, Seat, TableView } from "../api/types";
import { storyDeploySeat } from "./activation";
import { jumped, undid } from "./moments";

export type Recap = {
  /** end：这一轮打完，进状态阶段；start：新的一轮开始。 */
  at: "end" | "start";
  round: number;
  /** 谁先手；这一轮刚结束时不说。 */
  first: Seat | null;
  threat: { from: number; to: number } | null;
  scores: { seat: Seat; from: number; to: number }[];
  /** 新上场的，同一方同一种单位并在一起。 */
  arrivals: { owner: Owner; unitDefId: string; n: number }[];
  /** 从横置翻回来的牌（看得见的才有）。 */
  ready: { seat: Seat; defIds: string[] }[];
};

const plain = (v: TableView): Recap => ({ at: "start", round: v.round, first: v.initiative, threat: null, scores: [], arrivals: [], ready: [] });

/** 只报第几回合、谁先手，没有别的变化。 */
export const isPlain = (r: Recap) => !r.threat && !r.scores.length && !r.arrivals.length && !r.ready.length;

/** from 是上一次说完时的桌面。威胁在进状态阶段时已经说过，部署花掉的不再说一遍。 */
export function recapOf(from: TableView, to: TableView, at: Recap["at"]): Recap {
  const moved = (id: string) => {
    const [a, b] = [from, to].map((v) => v.trackers.find((t) => t.id === id)?.value);
    return a !== undefined && b !== undefined && a !== b ? { from: a, to: b } : null;
  };
  const stood = new Set(from.figures.filter((f) => f.x !== null && !f.defeated).map((f) => f.id));
  const arrivals = new Map<string, Recap["arrivals"][number]>();
  for (const f of to.figures) {
    if (f.x === null || f.defeated || stood.has(f.id)) continue;
    const key = `${f.owner} ${f.unitDefId}`;
    arrivals.set(key, { owner: f.owner, unitDefId: f.unitDefId, n: (arrivals.get(key)?.n ?? 0) + 1 });
  }
  const spent = new Set(from.zones.flatMap((z) => z.cards.filter((c) => c.exhausted).map((c) => c.id)));
  return {
    at, round: at === "end" ? from.round : to.round, first: at === "end" ? null : to.initiative,
    threat: from.phase === "status" ? null : moved("threat"),
    scores: (["p1", "p2"] as const).flatMap((seat) => { const m = moved(`vp-${seat}`); return m ? [{ seat, ...m }] : []; }),
    arrivals: [...arrivals.values()],
    ready: (["p1", "p2"] as const).flatMap((seat) => {
      const defIds = to.zones.filter((z) => z.owner === seat && z.kind === "play").flatMap((z) => z.cards.filter((c) => c.defId && !c.exhausted && spent.has(c.id)).map((c) => c.defId!));
      return defIds.length ? [{ seat, defIds }] : [];
    }),
  };
}

/** 开局还没摆完：选组、部署、摆英雄，谁先手说了也不能动。 */
const settingUp = (v: TableView) => Boolean(v.action?.choice || storyDeploySeat(v));

/** 还在激活，没在走轮末的流程：从这里往后的变化都算这次换轮带来的。 */
const calm = (v: TableView) => v.phase !== "status" && !v.statusStarting && !v.statusEnding;

type Said = { view: TableView; base: TableView; recap: Recap | null; /** 简报关了，开局还没摆完：摆完再报第几回合。 */ due?: boolean };

/** 刚打开页面。简报读过就不再弹，刷新回来时开局还没摆完、也没人激活过，照样欠着一声先手。 */
export function firstLook(view: TableView): Said {
  const opening = view.mode === "campaign" && view.round === 1 && !view.activation && !view.groups.some((g) => g.activated || g.activationsUsed);
  return { view, base: view, recap: null, due: opening && settingUp(view) };
}

/**
 * 拿新的一份桌面和说过的比：要说就给出 recap。撤销了连没说完的也不说，从恢复后的桌面重新记；断线补上来的只报第几回合。
 * brief 是新的演法：只在换到下一回合时报一声第几回合，变了什么看战报；断线、撤销的不报，正报着的也收起。
 */
export function nextRecap(was: Said, view: TableView, brief = false): Said {
  const next = brief ? { view, base: view, recap: jumped(was.view, view) ? null : view.round > was.view.round ? plain(view) : was.recap } : turned(was, view);
  if (!was.due || next.recap) return next;
  return settingUp(view) ? { ...next, due: true } : { ...next, recap: plain(view) };
}

function turned({ view: prev, base, recap }: Said, view: TableView): Said {
  if (jumped(prev, view)) {
    if (view.round > prev.round) return { view, base: view, recap: plain(view) };
    // 断线时退回去的看不到撤销那一条：说着“这一轮打完”，桌面却还在激活。
    const back = undid(view) || view.seq < prev.seq || view.round < prev.round || (recap?.at === "end" && view.phase !== "status");
    return { view, base: view, recap: back ? null : recap };
  }
  if (view.round > prev.round) return { view, base: view, recap: recapOf(base, view, "start") };
  if (view.phase === "status" && prev.phase !== "status") return { view, base: view, recap: recapOf(base, view, "end") };
  return { view, base: calm(view) ? view : base, recap };
}

/** open 是开局关了简报，报一声第几回合，还在摆就等摆完再报；cut 是正说着被攻击、检定打断。 */
export function useRecap(view: TableView, brief = false): { recap: Recap | null; open: () => void; done: () => void; cut: () => void } {
  const ref = useRef<Said>(null!);
  const [, redraw] = useState(0);
  ref.current ??= firstLook(view);
  // 在渲染里算：它盖着地图时，这一步的变化要从第一次画出来就攒着。
  if (ref.current.view !== view) ref.current = nextRecap(ref.current, view, brief);
  const set = (recap: Recap | null) => {
    ref.current = { ...ref.current, recap };
    redraw((n) => n + 1);
  };
  return { recap: ref.current.recap, open: () => (settingUp(ref.current.view) ? void (ref.current.due = true) : set(plain(ref.current.view))), done: () => set(null), cut: () => ref.current.recap && isPlain(ref.current.recap) && set(null) };
}
