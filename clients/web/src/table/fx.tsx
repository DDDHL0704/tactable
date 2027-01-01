// 特效的形状：出手的短尾和刀弧、落在格子上的碎弧、弯钩、短刻、破角。地图（平面用 svg，立体画成贴图）、战斗画面的牌边和波及那几行都从这里取，是同一个样子。

import type { Burst } from "./bursts";

/** 落在那一格上的：爆炸波及是三段碎弧，顺劈是弯钩，别的效果是两边的短刻，打坏的门和箱子是四个破角。 */
export type Landed = "arc" | "hook" | "tick" | "chips";
/** 身上带着就一直画在脚下的：专注是四角的准星，隐匿是两段错开的断弧，负伤是底座左下角的缺口。得到的那一下从外面扣进来。 */
export type Body = "focused" | "hidden" | "wounded";
/** 箱子打开：框的上沿向两边弹开，中间一把弹开的锁。手机上只画锁。 */
export type Opened = "lid";
/** 出手的：远程是一截短尾，近战是一道刀弧。都朝右画，用的时候转过去。 */
export type Swing = "bolt" | "slash";
export type FxKind = Landed | Body | Opened | Swing;

/** ink 是 bridge.css 里的颜色名。wide 的手机上不画。fill 是涂满，不描边。 */
export type Line = { d: string; ink: string; w: number; opacity?: number; wide?: true; fill?: true };

/** 四周的画在 64×64 的框里，中心是那一格的正中；出手的两样是 128×64。每一笔底下先垫一道深的，压在什么板块上都看得清。 */
export const FX: Record<FxKind, Line[]> = {
  arc: [
    { d: "M57.4 37.4A26 26 0 0 1 44.2 55M13.6 50.4A26 26 0 0 1 6.1 29.7M21.8 8.1A26 26 0 0 1 43.8 8.8", ink: "--fx-blast", w: 7 },
    { d: "M39 58.5h.01M4.6 23.5h.01M50 12h.01", ink: "--fx-blast", w: 7, wide: true },
  ],
  hook: [{ d: "M9 48Q36 4 57 33L46 29", ink: "--fx-cleave", w: 7 }],
  tick: [
    { d: "M6 25 14 29M58 25 50 29", ink: "--fx-tick", w: 6 },
    { d: "M6 37 14 34M58 37 50 34", ink: "--fx-tick", w: 6, wide: true },
  ],
  chips: [
    { d: "M5 19V5H19M59 45V59H45", ink: "--fx-chip", w: 7 },
    { d: "M45 5H59V19M19 59H5V45", ink: "--fx-chip", w: 7, wide: true },
  ],
  focused: [
    { d: "M5 17V5H17M59 47V59H47", ink: "--fx-focus", w: 5 },
    { d: "M47 5H59V17M17 59H5V47", ink: "--fx-focus", w: 5, wide: true },
  ],
  hidden: [
    { d: "M27 3A29.5 29.5 0 0 0 7 48", ink: "--fx-hidden", w: 5 },
    { d: "M37 61A29.5 29.5 0 0 0 57 16", ink: "--fx-hidden", w: 5, wide: true },
  ],
  wounded: [{ d: "M1 35 19 38 17 44 28 47 20 52 23 63Q7 57 1 35Z", ink: "--fx-wound", w: 2, fill: true }],
  lid: [
    { d: "M11 20V58H53V20M11 20 3 7M53 20 61 7", ink: "--fx-lid", w: 5, wide: true },
    { d: "M22 27H42V43H22Z", ink: "--fx-lid", w: 3, fill: true },
    { d: "M26 27V18A6.5 6.5 0 0 1 38.5 15", ink: "--fx-lid", w: 4 },
  ],
  bolt: [
    { d: "M22 32H106", ink: "--fx-hot", w: 40, opacity: 0.35, wide: true },
    { d: "M15 32H113", ink: "--fx-hot", w: 22 },
    { d: "M34 32H113", ink: "--fx-core", w: 11 },
  ],
  slash: [
    { d: "M20 4Q139 32 20 60 62 32 20 4Z", ink: "--fx-cleave", w: 2, fill: true },
    { d: "M20 4Q139 32 20 60", ink: "--fx-lit", w: 4 },
  ],
};

/** 出手的有多长（最长）、多宽，按几格算。 */
export const SWING: Record<Swing, { long: number; wide: number }> = { bolt: { long: 1.2, wide: 0.42 }, slash: { long: 0.5, wide: 1 } };
/** 短尾画多长：近处短一点。贴着打的没有地方飞，只在枪口亮一下。 */
export const boltLong = (far: number) => (far < 0.24 ? 0.2 : Math.min(SWING.bolt.long, far * 0.6));

/** 落在格子上多久、从多大到多大（几格）。 */
export const LAND: Record<Landed | Body | Opened, { ms: number; from: number; to: number }> = {
  arc: { ms: 420, from: 0.84, to: 1.16 },
  hook: { ms: 420, from: 1.05, to: 0.94 },
  tick: { ms: 340, from: 1.1, to: 1.1 },
  chips: { ms: 460, from: 0.9, to: 1.12 },
  lid: { ms: 240, from: 0.88, to: 1.06 },
  // 前六成半扣到位，后面化进一直画着的那个。
  focused: { ms: 250, from: 1.35, to: 1 },
  hidden: { ms: 280, from: 1.25, to: 1 },
  wounded: { ms: 280, from: 1.4, to: 1 },
};

/** 几处一起落时电脑上最多画四处，手机上两处：先画打坏的，再画波及的。没画上的字照样冒。 */
export const roomFor = (phone: boolean) => (phone ? 2 : 4);
const RANK: (Landed | Body)[] = ["chips", "wounded", "arc", "hook", "tick", "focused", "hidden"];
export function fxOf(bursts: Burst[] | undefined, most: number): (Burst & { fx: Landed | Body })[] {
  const list = (bursts ?? []).filter((b): b is Burst & { fx: Landed | Body } => b.fx !== undefined);
  const when = (b: Burst) => b.start + b.delay;
  return list.filter((b) => list.filter((x) => when(x) === when(b)).sort((x, y) => RANK.indexOf(x.fx) - RANK.indexOf(y.fx)).indexOf(b) < most);
}

/** 手机宽的窗口：和样式表里的 640 是同一条线。 */
export const phoneWide = () => window.matchMedia("(max-width: 640px)").matches;

export const FxShape = ({ kind }: { kind: FxKind }) => (
  <g className="fx" strokeLinecap="round" strokeLinejoin="round" fill="none">
    {FX[kind].map((l) => (
      <g key={l.d} className={l.wide && "wide"} opacity={l.opacity}>
        {!l.opacity && <path className="under" d={l.d} stroke="var(--fx-ink)" strokeWidth={l.w + 4} />}
        <path d={l.d} stroke={`var(${l.ink}, currentColor)`} strokeWidth={l.w} fill={l.fill && `var(${l.ink}, currentColor)`} />
      </g>
    ))}
  </g>
);
