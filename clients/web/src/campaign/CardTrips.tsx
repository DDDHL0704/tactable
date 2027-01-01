import { Component, useLayoutEffect, useRef, type CSSProperties } from "react";
import type { CardDef } from "../api/types";
import { zhName } from "../table/labels";
import { reducedMotion } from "../table/moments";
import { CardArt } from "./CardRack";
import { toBody } from "./StoryParts";
import { tripsOf, type Trip, type TripLine } from "./trips";
import "./trips.css";

const FLY = 420;
/** 几张一起到手时依次晚一点。 */
const NEXT = 110;
/** n 张牌都落到手里要多久，再多也不让人等过 0.7 秒。多出来的是等桌面推过来的那一下。 */
export const flyMs = (n: number) => (n && !reducedMotion() ? Math.min(700, FLY + (n - 1) * NEXT + 80) : 0);

type Box = { x: number; y: number; w: number; h: number };
type Flight = { key: string; cardId: string; from: Box; to: Box | null; away: boolean; wait: number };
type Props = { log: TripLine[] | null | undefined; cards: Map<string, CardDef> };

const boxOf = (e: Element): Box => {
  const r = e.getBoundingClientRect();
  return { x: r.left + r.width / 2, y: r.top + r.height / 2, w: r.width, h: r.height };
};
/** 中心在屏幕里的才算摆着。 */
const inSight = (b: Box) => b.w > 0 && b.x > 0 && b.y > 0 && b.x < innerWidth && b.y < innerHeight;
const marked = (at: string) => [...document.querySelectorAll(`[data-at~=${JSON.stringify(at)}]`)];
/** 收牌的位置。新到手的那张自己有一段入场，量的时候还在半空；飞过去就是它的入场，先收掉。 */
const landing = (at: string) =>
  marked(at).map((e) => {
    if (at.startsWith("own:")) for (const a of e.getAnimations()) a.finish();
    return { e, box: boxOf(e) };
  });

/**
 * 牌换了手就走一趟：从原来的位置飞到收牌的人那里；离开的原地抬起来淡掉。不挡点击，也不让谁等。
 * 哪张牌摆在哪由各页在元素上写 data-at。成交那一下货架就把牌撤了，所以要在改页面以前量好位置。
 */
export class CardTrips extends Component<Props, { flights: Flight[] }> {
  state = { flights: [] as Flight[] };
  private n = 0;

  getSnapshotBeforeUpdate(prev: Props): { trip: Trip; from: Box | null }[] | null {
    if (prev.log === this.props.log || reducedMotion()) return null;
    const trips = tripsOf(prev.log ?? [], this.props.log ?? []);
    return trips.length ? trips.map((trip) => ({ trip, from: trip.from.flatMap(marked).map(boxOf).find(inSight) ?? null })) : null;
  }

  componentDidUpdate(_: Props, __: unknown, found: { trip: Trip; from: Box | null }[] | null) {
    if (!found) return;
    const flights = found.flatMap(({ trip, from }, i): Flight[] => {
      const start = from ?? trip.from.flatMap(marked).map(boxOf).find(inSight);
      if (!start) return [];
      const wait = i * NEXT;
      // 前面的记号先认；同一个记号有几处时落在最大的一处（结算页名字旁边也有小头像），一样大就落最近的。
      const end = trip.to.map((at) => landing(at).filter((x) => inSight(x.box)).sort((a, b) => Math.round(b.box.h - a.box.h) || Math.hypot(a.box.x - start.x, a.box.y - start.y) - Math.hypot(b.box.x - start.x, b.box.y - start.y))[0]).find(Boolean);
      // 落到持有的那一排时，先别露出来，等飞到了再摆上。
      if (end && !end.e.matches("[data-at^='who:']")) end.e.animate([{ opacity: 0 }, { opacity: 0 }], wait + FLY - 60);
      return [{ key: `${++this.n}`, cardId: trip.cardId, from: start, to: end?.box ?? null, away: trip.to.length === 0, wait }];
    });
    if (flights.length) this.setState((s) => ({ flights: [...s.flights, ...flights] }));
  }

  render() {
    return this.state.flights.length > 0 && toBody(this.state.flights.map((f) => <Flying key={f.key} f={f} card={this.props.cards.get(f.cardId)} onDone={() => this.setState((s) => ({ flights: s.flights.filter((x) => x !== f) }))} />));
  }
}

function Flying({ f, card, onDone }: { f: Flight; card: CardDef | undefined; onDone: () => void }) {
  const ref = useRef<HTMLDivElement>(null);
  const done = useRef(onDone);
  done.current = onDone;
  useLayoutEffect(() => {
    const el = ref.current!;
    const [w, h] = [el.offsetWidth, el.offsetHeight];
    const at = (b: { x: number; y: number }, scale: number, dy = 0) => `translate(${b.x - w / 2}px, ${b.y - h / 2 + dy}px) scale(${scale})`;
    const start = { transform: at(f.from, 1), opacity: 1 };
    const frames = f.to
      ? [start, { transform: at({ x: (f.from.x + f.to.x) / 2, y: Math.min(f.from.y, f.to.y) + Math.abs(f.from.y - f.to.y) * 0.35 }, 1.04), opacity: 1, offset: 0.45 }, { transform: at(f.to, Math.min(1, f.to.h / h)), opacity: 0.9 }]
      : // 收的那一排不在眼前：往下收，和卖掉的往上走分得开。
        [start, { transform: at(f.from, 1.04, f.away ? -18 : 14), opacity: 1, offset: 0.35 }, { transform: at(f.from, 0.92, f.away ? -64 : 90), opacity: 0 }];
    const move = el.animate(frames, { duration: FLY, delay: f.wait, easing: "cubic-bezier(0.4, 0.1, 0.3, 1)", fill: "both" });
    move.onfinish = () => done.current();
    return () => {
      move.onfinish = null;
      move.cancel();
    };
  }, []);
  return (
    <div ref={ref} className="card-trip" style={{ "--w": `${Math.round(Math.min(150, Math.max(64, f.from.w)))}px` } as CSSProperties} aria-hidden>
      <CardArt card={card} />
      <span>{card ? zhName(card) : ""}</span>
    </div>
  );
}
