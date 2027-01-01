// 牌从哪来、到哪去：把战报里的换区并成桌上看得见的几下，再算每一下停在哪。

import type { LogChange, Seat, Zone } from "../api/types";
import type { Cue } from "./play";

/** owned 是服务器没说在哪一区，removed 是移出对局。 */
type Spot = Zone["kind"] | "owned" | "removed";
type End = { spot: Spot; seat: Seat | null };
/** 一叠牌换一次地方。cards、units 是看得见的牌面（定义编号），都没有就是 count 张牌背。 */
export type Pass = {
  /** 这一步里从第几毫秒起演。 */
  at: number;
  from: End;
  to: End;
  /** 停在谁那一边露面：收牌的一方优先。 */
  seat: Seat;
  cards: string[];
  units: string[];
  count: number;
  shuffle: boolean;
  /** 亮给大家看的、对方手里出来的，多停一会儿才看得清；自己的牌回头在手里还能看。 */
  read: boolean;
};

const LAND: Record<NonNullable<LogChange["destination"]>, Spot> = { top: "deck", bottom: "deck", shuffle: "deck", discard: "discard", hand: "hand", stay: "play" };

const same = (a: End, b: End) => a.spot === b.spot && a.seat === b.seat;

/**
 * 一步里的换区并成几下：同一个方向连着来的并成一叠；同一张牌打出去又弃掉的接成一路，不露两次面。
 * 翻面和原地没动的不演。
 */
export function passesOf(cues: Cue[], zones: Zone[], me: Seat | null): Pass[] {
  const end = (id: string | undefined): End => {
    if (id === "removed") return { spot: id, seat: null };
    const z = zones.find((x) => x.id === id);
    return { spot: z?.kind ?? "owned", seat: z?.owner ?? null };
  };
  const out: (Pass & { past: End[] })[] = [];
  for (const cue of cues) {
    if (cue.kind !== "cards") continue;
    const { changes: [c], by, at } = cue;
    const shuffle = c.event === "shuffle";
    const open = c.kind === "reveal";
    if (c.event === "flipUp" || c.event === "flipDown" || (!open && !shuffle && c.fromZoneId === c.toZoneId)) continue;
    const from = end(c.fromZoneId);
    const to = open ? { spot: c.destination ? LAND[c.destination] : ("owned" as const), seat: from.seat ?? by } : end(c.toZoneId);
    const id = c.cardId;
    const on = id && !shuffle ? out.filter((p) => !p.shuffle && p.cards.includes(id) && (same(p.to, from) || (same(p.to, to) && p.past.some((x) => same(x, from))))).at(-1) : undefined;
    if (on) {
      on.past.push(on.to);
      on.to = to;
      continue;
    }
    const last = out.at(-1);
    const units = c.revealed ?? [];
    const count = shuffle ? 1 : (c.amount ?? Math.max(1, units.length));
    const read = open || (Boolean(id) && by !== me);
    if (last && !shuffle && !last.shuffle && same(last.from, from) && same(last.to, to) && last.read === read && Boolean(last.cards.length) === Boolean(id)) {
      if (id) last.cards.push(id);
      last.units.push(...units);
      last.count += count;
      continue;
    }
    out.push({ at, from, to, past: [], seat: to.seat ?? from.seat ?? by ?? "p1", cards: id ? [id] : [], units: [...units], count, shuffle, read });
  }
  return out.map(({ past: _, ...p }) => p);
}

type Box = Pick<DOMRect, "left" | "right" | "top" | "bottom">;
const EDGE = 12;

/** 停在哪（左上角）：队伍那一栏靠里的一侧，和“牌”那个键对齐；手机上队伍占满一行，就停在它朝里的那一边。slot 是这一步里的第几叠。 */
export function holdAt(squad: Box, chip: Box, size: { w: number; h: number }, screen: { w: number; h: number }, slot: number): { x: number; y: number } {
  const inside = (v: number, max: number) => Math.max(EDGE, Math.min(v, max - EDGE));
  const shift = slot * (size.w + 10);
  const leftSide = squad.left + squad.right < screen.w;
  const room = leftSide ? screen.w - squad.right : squad.left;
  if (room > size.w + 2 * EDGE) return { x: inside(leftSide ? squad.right + EDGE + shift : squad.left - EDGE - size.w - shift, screen.w - size.w), y: inside((chip.top + chip.bottom - size.h) / 2, screen.h - size.h) };
  const upper = squad.top + squad.bottom < screen.h;
  return { x: inside(chip.right - size.w - shift, screen.w - size.w), y: inside(upper ? squad.bottom + EDGE : squad.top - EDGE - size.h, screen.h - size.h) };
}
