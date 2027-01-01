import { useSyncExternalStore } from "react";
import { IconSound } from "./icons";

/**
 * 提示音：全部用 WebAudio 现场合成，不带音频文件。静音记在本机，大厅、战役页、桌面共用一个开关。
 */
export type Cue = "turn" | "roll" | "hit" | "pass" | "defeat" | "door" | "round" | "won" | "lost" | Beat;
/** 战斗画面里和图形同一拍响的短音：开枪、挥刀、花电、抗电、盾挡、大防御、差一点够不到、被效果弄空、掉一点、掉两点以上、负伤换面、爆炸；ail、spike、spill 是状态、地形、疲劳溢出让人掉的血，比命中轻得多；toll 是新轮号落定，轮到自己时尾巴上叠 mine；slide 是门滑开，latch 是箱子的锁舌弹开。 */
type Beat = "shot" | "slash" | "spend" | "evade" | "block" | "dodge" | "short" | "break" | "tap" | "blow" | "wound" | "blast" | "toll" | "mine" | "slide" | "latch" | "step" | "plant" | "ail" | "spike" | "spill" | Body;
/** 棋子得到专注、隐匿，和脚下的形状同一拍。负伤用 wound 那一声。 */
type Body = "focused" | "hidden";

/** 一个音：从 at 秒开始响 len 秒，音高从 from 滑到 to。 */
type Tone = { at: number; len: number; wave: OscillatorType; from: number; to: number; gain: number };
/** 一段噪声：过一个带通滤波，中心频率从 from 滑到 to。骰子落桌、击中、门的摩擦声都靠它。 */
type Hiss = { at: number; len: number; from: number; to: number; gain: number };

type Sound = { len: number; tones?: Tone[]; hiss?: Hiss[]; /** 到点就响，不排在前一声后面。 */ snap?: true };

/** 短音按“音高从几到几、多少毫秒、多响”写：t 是闷响，n 是沙沙声。 */
const t = (from: number, to: number, ms: number, gain: number): Tone => ({ at: 0, len: ms / 1000, wave: "triangle", from, to, gain });
const n = (from: number, to: number, ms: number, gain: number): Hiss => ({ at: 0, len: ms / 1000, from, to, gain });
const beat = (tones: Tone[], hiss: Hiss[]): Sound => ({ len: Math.max(...[...tones, ...hiss].map((x) => x.len)), tones, hiss, snap: true });

const CUES: Record<Cue, Sound> = {
  // 叫人回来的那一声：上行两个音，和下面几个闷响分得开。
  turn: {
    len: 0.45,
    tones: [
      { at: 0, len: 0.16, wave: "sine", from: 660, to: 660, gain: 0.2 },
      { at: 0.13, len: 0.32, wave: "sine", from: 990, to: 990, gain: 0.2 },
    ],
  },
  // 几下越来越密、越来越轻的磕碰。
  roll: { len: 0.4, hiss: [0, 0.11, 0.2, 0.27, 0.32].map((at, i) => ({ at, len: 0.045, from: 2600 - i * 250, to: 1500, gain: 0.32 - i * 0.05 })) },
  hit: { len: 0.2, tones: [{ at: 0, len: 0.16, wave: "triangle", from: 190, to: 70, gain: 0.34 }], hiss: [{ at: 0, len: 0.09, from: 1400, to: 500, gain: 0.3 }] },
  // 检定通过：比叫人回来那两声低、短。
  pass: {
    len: 0.3,
    tones: [
      { at: 0, len: 0.12, wave: "triangle", from: 392, to: 392, gain: 0.2 },
      { at: 0.09, len: 0.2, wave: "triangle", from: 587, to: 587, gain: 0.2 },
    ],
  },
  defeat: { len: 0.45, tones: [{ at: 0, len: 0.45, wave: "triangle", from: 230, to: 48, gain: 0.36 }], hiss: [{ at: 0, len: 0.2, from: 900, to: 200, gain: 0.25 }] },
  door: { len: 0.4, tones: [{ at: 0.32, len: 0.08, wave: "triangle", from: 110, to: 80, gain: 0.3 }], hiss: [{ at: 0, len: 0.34, from: 350, to: 1500, gain: 0.2 }] },
  round: {
    len: 0.45,
    tones: [
      { at: 0, len: 0.45, wave: "triangle", from: 147, to: 147, gain: 0.24 },
      { at: 0.06, len: 0.39, wave: "triangle", from: 220, to: 220, gain: 0.16 },
    ],
  },
  // 任务打完，和标题两端扣住同一下：赢了是低沉的金属合扣带一点亮尾，输了只有一声闷响。
  won: { len: 0.3, tones: [{ at: 0, len: 0.16, wave: "triangle", from: 150, to: 98, gain: 0.3 }, { at: 0.05, len: 0.25, wave: "sine", from: 784, to: 784, gain: 0.08 }], hiss: [{ at: 0, len: 0.05, from: 2600, to: 1200, gain: 0.12 }] },
  lost: { len: 0.22, tones: [{ at: 0, len: 0.22, wave: "triangle", from: 104, to: 82, gain: 0.16 }] },
  toll: beat([t(147, 92, 240, 0.28)], [n(700, 260, 60, 0.1)]),
  mine: beat([t(1180, 1180, 160, 0.09)], []),
  // 滑过去，碰到止挡，收干净：220 毫秒里完，不拖到接着登场的那几个。
  slide: { len: 0.22, snap: true, hiss: [{ at: 0, len: 0.15, from: 420, to: 1700, gain: 0.16 }], tones: [{ at: 0.15, len: 0.07, wave: "triangle", from: 150, to: 92, gain: 0.24 }] },
  latch: { len: 0.14, snap: true, hiss: [{ at: 0, len: 0.03, from: 3600, to: 2000, gain: 0.1 }, { at: 0.075, len: 0.035, from: 2600, to: 1300, gain: 0.12 }], tones: [{ at: 0.075, len: 0.065, wave: "triangle", from: 880, to: 420, gain: 0.08 }] },
  // 走路只响两下：抬脚轻轻一叩，落定沉一点。
  step: beat([t(260, 170, 34, 0.06)], [n(1900, 900, 18, 0.03)]),
  plant: beat([t(165, 84, 78, 0.13)], [n(900, 380, 30, 0.05)]),
  shot: beat([t(940, 130, 88, 0.08)], [n(4800, 760, 64, 0.1)]),
  slash: beat([], [n(450, 2450, 80, 0.08)]),
  spend: beat([t(880, 440, 74, 0.08)], []),
  evade: beat([], [n(2600, 980, 42, 0.06)]),
  block: beat([t(620, 310, 86, 0.12)], [n(3100, 1400, 32, 0.09)]),
  dodge: beat([], [n(3200, 480, 145, 0.14)]),
  short: beat([], [n(1200, 420, 72, 0.06)]),
  break: beat([t(520, 240, 90, 0.05)], []),
  // 打中是这一下最重的一声，和原来的命中一样响；只掉一点的轻一半。
  tap: beat([t(210, 115, 95, 0.18)], []),
  blow: beat([t(190, 75, 145, 0.34)], [n(1450, 480, 65, 0.24)]),
  // 往下一沉；从底下往上一顶；满了的一响，接着漏下去。
  ail: beat([t(340, 205, 110, 0.11)], []),
  spike: beat([t(105, 190, 85, 0.11)], [n(520, 2300, 75, 0.08)]),
  spill: { len: 0.2, snap: true, tones: [{ at: 0, len: 0.05, wave: "triangle", from: 560, to: 560, gain: 0.07 }, { at: 0.08, len: 0.12, wave: "triangle", from: 420, to: 250, gain: 0.1 }] },
  wound: beat([t(260, 390, 105, 0.09)], []),
  blast: beat([t(132, 58, 160, 0.1)], [n(1800, 210, 170, 0.14)]),
  focused: beat([t(1560, 1180, 46, 0.09)], [n(5200, 2600, 30, 0.09)]),
  hidden: beat([], [n(900, 2300, 130, 0.07)]),
};

const KEY = "tactable.muted";
let muted = localStorage.getItem(KEY) === "1";
const watchers = new Set<() => void>();

let audio: AudioContext | null = null;
let noise: AudioBuffer | null = null;
/** 排出去的声音都从这里出。 */
let out: GainNode | null = null;
/** 上一声到什么时候完：挨着来的几声排开，不叠成一团。 */
let busyUntil = 0;
/** 换轮那一声是什么时候起的。 */
let tolled = -1;
/** 换轮正好轮到自己：不另起一声，在它的尾巴上叠一个亮音，合起来不到 0.4 秒。 */
const TAIL = 0.2;

// 浏览器要等人点过页面才让出声：点一下或按一下键就打开。在那之前的提示音直接丢掉，不攒着一起响。
const unlock = () => {
  if (audio?.state === "running") return;
  audio ??= new AudioContext();
  void audio.resume();
};
window.addEventListener("pointerdown", unlock, true);
window.addEventListener("keydown", unlock, true);

// 同一间房（同一个地址）开着几个标签页时，只有最后点过、切到过的那一页出声；它关掉或去了别处，剩下的接着响。
const tabs = new BroadcastChannel("tactable.voice");
let voice = true;
const speak = () => {
  voice = true;
  tabs.postMessage({ at: location.hash, on: true });
};
const hush = (hash: string) => voice && tabs.postMessage({ at: hash, on: false });
tabs.onmessage = ({ data }: MessageEvent<{ at: string; on: boolean }>) => {
  if (data.at === location.hash) voice = !data.on;
};
window.addEventListener("pointerdown", speak, true);
window.addEventListener("focus", speak);
window.addEventListener("pagehide", () => hush(location.hash));
window.addEventListener("hashchange", (e) => {
  hush(new URL(e.oldURL).hash);
  speak();
});

/** 已经排出去、还没响完的都不要了：静音、切到别的标签页。之后再响的另起一条。 */
function cut() {
  out?.disconnect();
  out = null;
  busyUntil = 0;
}
document.addEventListener("visibilitychange", () => document.hidden && cut());

/** 响一声；delay 是晚多少毫秒响（命中要等骰子落定），loud 是几成响。 */
export function playCue(cue: Cue, delay = 0, loud = 1) {
  if (muted || !voice || audio?.state !== "running") return;
  const tail = tolled + TAIL - audio.currentTime;
  if (cue === "turn" && tail > 0) return playCue("mine", tail * 1000);
  if (cue === "toll") tolled = audio.currentTime;
  const { len, tones = [], hiss = [], snap } = CUES[cue];
  const due = audio.currentTime + delay / 1000;
  const start = snap ? due : Math.max(due, busyUntil);
  if (!snap) busyUntil = start + len;
  if (!out) (out = audio.createGain()).connect(audio.destination);
  // 起音留几毫秒、收尾按指数落下去，免得“啪”一声。
  const shape = (gain: number, at: number, length: number) => {
    const g = audio!.createGain();
    g.gain.setValueAtTime(0.0001, start + at);
    g.gain.exponentialRampToValueAtTime(gain * loud, start + at + (snap ? 0.003 : 0.008));
    g.gain.exponentialRampToValueAtTime(0.0001, start + at + length);
    g.connect(out!);
    return g;
  };
  for (const t of tones) {
    const o = audio.createOscillator();
    o.type = t.wave;
    o.frequency.setValueAtTime(t.from, start + t.at);
    o.frequency.exponentialRampToValueAtTime(t.to, start + t.at + t.len);
    o.connect(shape(t.gain, t.at, t.len));
    o.start(start + t.at);
    o.stop(start + t.at + t.len);
  }
  for (const h of hiss) {
    if (!noise) {
      noise = audio.createBuffer(1, audio.sampleRate / 2, audio.sampleRate);
      const data = noise.getChannelData(0);
      for (let i = 0; i < data.length; i++) data[i] = Math.random() * 2 - 1;
    }
    const n = audio.createBufferSource();
    n.buffer = noise;
    const f = audio.createBiquadFilter();
    f.type = "bandpass";
    f.frequency.setValueAtTime(h.from, start + h.at);
    f.frequency.exponentialRampToValueAtTime(h.to, start + h.at + h.len);
    n.connect(f).connect(shape(h.gain, h.at, h.len));
    n.start(start + h.at);
    n.stop(start + h.at + h.len);
  }
}

function setMuted(on: boolean) {
  muted = on;
  if (on) cut();
  localStorage.setItem(KEY, on ? "1" : "0");
  watchers.forEach((f) => f());
}

/** 静音开关：一个喇叭图标，静音时划一道。打开时响一声，听得到音量。 */
export function MuteButton() {
  const off = useSyncExternalStore(
    (f) => {
      watchers.add(f);
      return () => watchers.delete(f);
    },
    () => muted,
  );
  return (
    <button
      className="icon"
      aria-pressed={off}
      title={off ? "打开声音" : "静音"}
      onClick={() => {
        setMuted(!off);
        if (off) playCue("turn");
      }}
    >
      <IconSound size={16} off={off} />
    </button>
  );
}
