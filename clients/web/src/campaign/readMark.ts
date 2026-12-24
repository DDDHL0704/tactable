/**
 * 剧情事件读到哪了（存在本机）。一串连着的操作（推标记、中途问选择、再触发后面的剧情）共用一个序号，
 * 分几次发过来，只记序号会把后到的那几条当成读过，所以同一序号里再逐条记。
 */
export type ReadMark = { seq: number; keys: string[] | null };
type Seq = { id: string; seq: number };

/** 同一序号里同一事件可以发生几次，带上是第几次。 */
function keysOf(events: Seq[]): string[] {
  const times = new Map<string, number>();
  return events.map((e) => {
    const n = (times.get(`${e.seq}/${e.id}`) ?? 0) + 1;
    times.set(`${e.seq}/${e.id}`, n);
    return `${e.id}#${n}`;
  });
}

/** 把现有的都算读过。 */
export function readMark(events: Seq[]): ReadMark {
  const seq = Math.max(0, ...events.map((e) => e.seq));
  const keys = keysOf(events);
  return { seq, keys: keys.filter((_, i) => events[i].seq === seq) };
}

/** 旧版只存了一个数，那个序号的都算读过（keys 为 null）。 */
export function parseReadMark(stored: string | null): ReadMark | null {
  if (stored === null) return null;
  const v = JSON.parse(stored) as number | ReadMark;
  return typeof v === "number" ? { seq: v, keys: null } : v;
}

export function unreadEvents<T extends Seq>(events: T[], mark: ReadMark): T[] {
  const keys = keysOf(events);
  return events
    .filter((e, i) => e.seq > mark.seq || (e.seq === mark.seq && mark.keys !== null && !mark.keys.includes(keys[i])))
    .sort((a, b) => a.seq - b.seq);
}
