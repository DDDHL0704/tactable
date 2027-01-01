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
  /** 停在谁那一边露面：收牌的一方优先；借对方的牌用完就还的，停在借的人那边。 */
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
 * 一步里的换区并成几下。先一张一张接：打出去又弃掉的接成一路，不露两次面；再把挨着的或同一刻的、同一条路的并成一叠。
 * 反过来就错了：抽两张、打掉其中一张，会整叠一起飞进弃牌堆。翻面和原地没动的不演。
 */
export function passesOf(cues: Cue[], zones: Zone[], me: Seat | null): Pass[] {
  const end = (id: string | undefined): End => {
    if (id === "removed") return { spot: id, seat: null };
    const z = zones.find((x) => x.id === id);
    return { spot: z?.kind ?? "owned", seat: z?.owner ?? null };
  };
  const each: (Omit<Pass, "seat"> & { by: Seat | null; seat?: Seat })[] = [];
  for (const cue of cues) {
    if (cue.kind !== "cards") continue;
    const { changes: [c], by, at } = cue;
    const shuffle = c.event === "shuffle";
    const open = c.kind === "reveal";
    // 早先亮过、这时才知道去哪：牌面看过了，从亮着的地方收走。
    const late = !open && Boolean(c.destination);
    if (c.event === "flipUp" || c.event === "flipDown" || (!open && !late && !shuffle && c.fromZoneId === c.toZoneId)) continue;
    const start = end(c.fromZoneId);
    const shown = { spot: "owned" as const, seat: start.seat ?? by };
    const from = late ? shown : start;
    const to = c.destination ? { ...shown, spot: LAND[c.destination] } : open ? shown : end(c.toZoneId);
    const id = c.cardId;
    const on = id && !shuffle ? each.filter((p) => !p.shuffle && p.cards[0] === id && same(p.to, from)).at(-1) : undefined;
    if (on) {
      if (on.from.seat && on.to.seat && on.from.seat !== on.to.seat) on.seat ??= on.to.seat;
      on.to = to;
      continue;
    }
    const units = c.revealed ?? [];
    each.push({ at, from, to, by, cards: id ? [id] : [], units: [...units], count: shuffle ? 1 : (c.amount ?? Math.max(1, units.length)), shuffle, read: open || (Boolean(id) && by !== me && !late) });
  }
  const out: Pass[] = [];
  for (const { by, ...p } of each) {
    const seat = p.seat ?? p.to.seat ?? p.from.seat ?? by ?? "p1";
    const on = out.filter((o, i) => (o.at === p.at || i === out.length - 1) && !p.shuffle && !o.shuffle && same(o.from, p.from) && same(o.to, p.to) && o.seat === seat && o.read === p.read && Boolean(o.cards.length) === Boolean(p.cards.length)).at(-1);
    if (on) {
      on.cards.push(...p.cards);
      on.units.push(...p.units);
      on.count += p.count;
    } else out.push({ ...p, seat });
  }
  return out;
}

type Box = Pick<DOMRect, "left" | "right" | "top" | "bottom">;
const EDGE = 12;

/**
 * 停在哪（左上角）：队伍那一栏靠里的一侧，和“牌”那个键对齐；手机上队伍占满一行，就停在它朝里的那一边。
 * widths 是这一步里从头一叠到自己各多宽，挨着排，不压在一处。
 */
export function holdAt(squad: Box, chip: Box, widths: number[], h: number, screen: { w: number; h: number }): { x: number; y: number } {
  const inside = (v: number, max: number) => Math.max(EDGE, Math.min(v, max - EDGE));
  const w = widths.at(-1)!;
  const before = widths.slice(0, -1).reduce((sum, x) => sum + x + 10, 0);
  const row = (start: number, right: boolean) => inside(right ? start + before : start - before - w, screen.w - w);
  const leftSide = squad.left + squad.right < screen.w;
  const room = leftSide ? screen.w - squad.right : squad.left;
  if (room > w + 2 * EDGE) return { x: row(leftSide ? squad.right + EDGE : squad.left - EDGE, leftSide), y: inside((chip.top + chip.bottom - h) / 2, screen.h - h) };
  const upper = squad.top + squad.bottom < screen.h;
  // 头一叠和“牌”右边对齐，后面的往宽的那边排。
  const first = inside(chip.right - widths[0], screen.w - widths[0]);
  const right = chip.left + chip.right < screen.w;
  return { x: row(right ? first : first + widths[0], right), y: inside(upper ? squad.bottom + EDGE : squad.top - EDGE - h, screen.h - h) };
}
