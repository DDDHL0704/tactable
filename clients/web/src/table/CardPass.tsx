import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, Seat, TableView, UnitDef } from "../api/types";
import { CardFace } from "./CardArea";
import { holdAt, passesOf, type Pass } from "./passes";
import { instant } from "./follow";
import { zhName } from "./labels";
import { BEAT_MS, type Cue, type Play } from "./play";
import { cardImage } from "./UnitStats";

/** 露面、收走各多久；停多久看是谁的牌。全程不锁键，也不让后面的等。 */
const IN = 180;
const OUT = 260;
const HOLD = { back: 360, own: 900, read: 1900 };
/** 一叠最多摊开几张，多的写张数。 */
const FACES = 4;
const BACKS = 3;

type Shown = Pass & { key: string; step: number; start: number; slot: number };

/**
 * 牌换了地方，就在那一方的“牌”旁边露一下，再收进去、落掉或者淡掉。
 * covered 是战斗画面、剧情盖着：先攒着，收起来再演；clearAt 是那时地图上最后一笔伤害冒出来的时刻，排在它后面，不抢同一拍。
 * rushed 是积压了、前面几步直接摆到位：没有要演的，可牌没有收回去，攒着的、演着的都留着。
 */
export function CardPasses({ play, view, pkg, units, covered, clearAt, rushed }: { play: Play | null; view: TableView; pkg: ContentPackage; units: Map<string, UnitDef>; covered: boolean; clearAt: number; rushed: boolean }) {
  const [shown, setShown] = useState<Shown[]>([]);
  // 攒的是原始的几笔，到时候一起并：盖着的时候打出去、后来又弃掉的，只露一次面。
  const held = useRef(new Set<Cue>());
  const put = (cues: Cue[], step: number) => {
    const slots = { p1: 0, p2: 0 };
    const fresh = passesOf(cues, view.zones, view.you).map((p, i) => ({ ...p, key: `${step} ${i}`, step, start: step + p.at, slot: slots[p.seat]++ }));
    if (fresh.length) setShown((old) => [...old.filter((o) => !fresh.some((f) => f.key === o.key)), ...fresh]);
  };
  useEffect(() => {
    if (!play && rushed) return;
    // 撤销、跳到最新：没有要演的，正演着的、攒着的也收掉。
    if (!play || instant()) {
      held.current.clear();
      return setShown([]);
    }
    if (!covered) return put(play.cues, play.at);
    for (const c of play.cues) if (c.kind === "cards") held.current.add(c);
  }, [play]);
  useEffect(() => {
    if (covered || !held.current.size) return;
    const now = performance.now();
    put([...held.current].map((c) => ({ ...c, at: 0 })), clearAt > now ? clearAt + BEAT_MS : now);
    held.current.clear();
  }, [covered]);
  const last = (seat: Seat) => shown.filter((p) => p.seat === seat).at(-1)?.step;
  return shown.map((p) => <CardPass key={p.key} pass={p} late={last(p.seat) !== p.step} pkg={pkg} units={units} onDone={() => setShown((old) => old.filter((o) => o !== p))} />);
}

/** late：同一边又来了新的，这一叠别再停着。 */
function CardPass({ pass: p, late, pkg, units, onDone }: { pass: Shown; late: boolean; pkg: ContentPackage; units: Map<string, UnitDef>; onDone: () => void }) {
  const box = useRef<HTMLDivElement>(null);
  const run = useRef<{ move: Animation; leave: number } | null>(null);
  const done = useRef(onDone);
  done.current = onDone;
  const faces = [...p.cards.map((id) => ({ id, unit: false })), ...p.units.map((id) => ({ id, unit: true }))];
  const open = faces.length > 0;
  useLayoutEffect(() => {
    const el = box.current!;
    const squad = (seat: Seat) => document.querySelector(`.desk-squad.${seat}`);
    const chip = (seat: Seat) => squad(seat)?.querySelector(".desk-cards") ?? squad(seat);
    const home = squad(p.seat);
    if (!home) return done.current();
    const [w, h] = [el.offsetWidth, el.offsetHeight];
    const row = [...document.querySelectorAll<HTMLElement>(`.card-pass.${p.seat}[data-step="${p.step}"]`)].slice(0, p.slot + 1);
    const at = holdAt(home.getBoundingClientRect(), chip(p.seat)!.getBoundingClientRect(), row.map((e) => e.offsetWidth), h, { w: innerWidth, h: innerHeight });
    /** 收进谁的“牌”里：缩到那个键上。 */
    const tuck = (seat: Seat) => {
      const r = chip(seat)?.getBoundingClientRect();
      return { transform: r ? `translate(${r.left + r.width / 2 - w / 2}px, ${r.top + r.height / 2 - h / 2}px) scale(0.18)` : `translate(${at.x}px, ${at.y}px)`, opacity: 0 };
    };
    const rest = `translate(${at.x}px, ${at.y}px)`;
    const inHand = (spot: Pass["from"]["spot"]) => spot === "hand" || spot === "play";
    const from = inHand(p.from.spot) ? tuck(p.from.seat ?? p.seat) : p.from.seat && p.from.seat !== p.seat ? tuck(p.from.seat) : { transform: `${rest} translateY(-12px) scale(0.94)`, opacity: 0 };
    const to =
      p.to.seat && p.to.seat !== p.seat ? tuck(p.to.seat)
      : p.to.spot === "discard" ? { transform: `${rest} translateY(34px) rotate(5deg)`, opacity: 0, filter: "grayscale(1) brightness(0.5)" }
      : p.to.spot === "owned" || p.to.spot === "removed" || p.shuffle ? { transform: `${rest} scale(1.03)`, opacity: 0 }
      : tuck(p.to.seat ?? p.seat);
    const hold = p.shuffle ? HOLD.back : p.read ? HOLD.read : open ? HOLD.own : HOLD.back;
    const all = IN + hold + OUT;
    const still = { transform: rest, opacity: 1, filter: "none" };
    const delay = Math.max(0, p.start - performance.now()) + p.slot * 90;
    const move = el.animate([{ ...from, easing: "cubic-bezier(0.2, 0.8, 0.25, 1)" }, { ...still, offset: IN / all }, { ...still, offset: (IN + hold) / all, easing: "cubic-bezier(0.5, 0, 0.8, 0.4)" }, to], { duration: all, delay, fill: "both" });
    move.onfinish = () => done.current();
    run.current = { move, leave: delay + IN + hold };
    return () => {
      move.onfinish = null;
      move.cancel();
    };
  }, []);
  useEffect(() => {
    const r = run.current;
    if (late && r && Number(r.move.currentTime) < r.leave) r.move.currentTime = r.leave;
  }, [late]);
  const more = p.count > (open ? Math.min(faces.length, FACES) : 1);
  return (
    <div ref={box} data-step={p.step} className={["card-pass", p.seat, open ? "open" : "", p.shuffle && "shuffle"].filter(Boolean).join(" ")} aria-hidden>
      {open
        ? faces.slice(0, FACES).map((f, i) => {
            if (!f.unit)
              return (
                <div key={i} className={`mini-card card-peek ${p.seat}`}>
                  <CardFace def={pkg.cards.find((c) => c.id === f.id)} />
                </div>
              );
            const unit = units.get(f.id);
            const art = unit && cardImage(unit, pkg);
            return (
              <div key={i} className={`mini-card card-peek ${p.seat}`}>
                {art ? <img src={assetUrl(art)} alt="" /> : <strong>{unit ? zhName(unit) : "?"}</strong>}
              </div>
            );
          })
        : Array.from({ length: p.shuffle ? 2 : Math.min(p.count, BACKS) }, (_, i) => <i key={i} className={`card-back ${p.seat}`} />)}
      {more && <b>{p.count}</b>}
    </div>
  );
}
