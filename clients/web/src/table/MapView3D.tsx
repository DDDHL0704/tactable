import { useEffect, useRef, useState } from "react";
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { assetUrl } from "../api/rest";
import { retryLater } from "../api/retry";
import type { Figure, MapDef, MapImage, Owner, Token, TokenDef, UnitDef } from "../api/types";
import { maxHealth } from "./activation";
import { barSpots, lifeZoom, pickSpots, plateRow, roomFor, type BarSpot, type Box } from "./hudSpots";
import { figureNo, markerTotal, tokenLook, zhName } from "./labels";
import { cloneModel, loadModel, placeModel, placeTokenModel } from "./model3d";
import { clearShift, cornerBars, cornerMark, doorBrackets, doorFrame, doorSpan, edgeSegment, extendRoute, fitTop, FOLLOW_CELL, followShift, hpBarColor, inHexagon, isVoid, landOf, lookingClick, mapBounds, regionLabelAt, routeOpen, stackLayout, strayed, tokenLayout, ZONE_INSET, zoneShape, type Cover, type Frame, type MapRegion, type MapViewProps, type Ping, useWasdPan } from "./MapView";
import { BELOW, lifeOf, LINE, linesAbove, linesOver, rowAt } from "./bursts";
import { around, clears, closeUp, frameMap, type Head, type Placed, READ_CELL, roomAt, shortTop, spreads, spreadTop, TILT, TINY_CELL, within } from "./frameMap";
import { cardsBottom, duelSpot, spanOf } from "./duelFrame";
import { along, BURST_MS, footfalls, legs, reducedMotion, resumed, SLIDE_MS, trimmed, type FoeTrail, type Moments, type Slide } from "./moments";
import { bodiesOf } from "./conditionHints";
import { BodyMarks, facing, MapFx } from "./mapFx3d";
import { extraTags } from "./moveCost";
import type { DoorObject } from "./objects";
import { moving } from "./skin";
import { DOOR_GRIP, givesWay, HOLD_MS, onLitCell } from "./tap";
import { TOKEN_ICONS, iconInk, tokenIconKind } from "./tokenIcons";

/*
 * 3D 桌面：板块图平铺成桌面，单位和标记物用内容包里的 glTF 模型立在上面，没有模型的贴图代替。
 * 坐标：一格 = 1 个世界单位，格子 (x, y) 占 X∈[x, x+1]、Z∈[y, y+1]，Y 朝上。
 * 操作：左键拖空白处或按住 W、A、S、D 平移，按住 Shift（或 Ctrl、⌘）左键拖旋转，滚轮缩放；顶栏另有转 45° 的按钮。右键拖也能旋转，只当备用：
 * 按住右键拖常被浏览器或扩展的鼠标手势当成后退、关标签，网页拦不住，所以平时的操作都不靠右键。左键点棋子选中，按住拖到别的格子就是移动；点门交给桌面（开关、详情或攻击）。
 * 模型约定见 docs/CONTRACT.md 第 6 节（1 单位 = 1 格，最低点在 y=0，正面朝 +Z）。
 */

type Pick = { kind: "figure" | "token"; id: string } | { kind: "door"; id: string } | { kind: "rotate"; id: string } | { kind: "slot"; id: string };

/** 座位色取页面上的 --p1 / --p2 / --neutral（故事书战役里换成阵营色，见 StoryParts.useSeatPalette），读不到用默认色。 */
const SEAT_DEFAULT: Record<Owner, string> = { p1: "#e3625b", p2: "#5b95ec", neutral: "#a3a69c" };
function seatColors(el: Element): Record<Owner, string> {
  const cs = getComputedStyle(el);
  const pick = (s: Owner) => cs.getPropertyValue(`--${s}`).trim() || SEAT_DEFAULT[s];
  return { p1: pick("p1"), p2: pick("p2"), neutral: pick("neutral") };
}
/**
 * 画在地图上的颜色，和 2D 的样式表同一套：accent 是选中的圈，hint 是地形和通行例外（淡紫），region 是场景区域的点线，
 * choice 是指着的板块和区域，target 是能打的目标，pick 是等我挑的候选（带 Hot 的是正指着的那个），reach、far、pass 是能停的、
 * 要补疲劳的、只能路过的格子，rough 是困难地形的描边。
 */
const PLAIN = {
  skin: "",
  accent: 0xd8b169,
  hint: 0xb994f0,
  region: 0xf3ead8,
  choice: 0xff4f45,
  target: 0xff5546,
  targetHot: 0xffb4a8,
  pick: 0xf2c230,
  pickHot: 0xffe58a,
  reach: 0x5fc98b,
  far: 0xff8a3d,
  pass: 0xe8b14a,
  rough: 0xe8b14a,
  hp: undefined as number[][] | undefined,
  /** 门和物件的生命条，换了皮和人分两种颜色。 */
  life: "#cfe6f0",
  wound: "#ff4f45",
  num: "'DIN Alternate', -apple-system, sans-serif",
};
let ink = PLAIN;
/** 换了皮就从页面变量里取色，挂上地图时取一次。没换皮用上面固定的一套。 */
function readInk(el: Element): typeof PLAIN {
  const skin = document.documentElement.dataset.skin;
  if (!skin) return PLAIN;
  const cs = getComputedStyle(el);
  const v = (name: string) => new THREE.Color(cs.getPropertyValue(name).trim());
  const hot = (c: THREE.Color) => c.clone().lerp(new THREE.Color(0xffffff), 0.55).getHex();
  const [amber, red, lit] = [v("--accent"), v("--danger"), v("--lit")];
  const rgb = (name: string) => {
    const n = v(name).getHex();
    return [n >> 16, (n >> 8) & 255, n & 255];
  };
  return {
    ...PLAIN,
    skin,
    accent: amber.getHex(),
    region: lit.getHex(),
    choice: red.getHex(),
    target: red.getHex(),
    targetHot: hot(red),
    pick: amber.getHex(),
    pickHot: hot(amber),
    reach: new THREE.Color(`rgb(${cs.getPropertyValue("--reach")})`).getHex(),
    far: amber.getHex(),
    pass: new THREE.Color(`rgb(${cs.getPropertyValue("--reach")})`).lerp(new THREE.Color(0x000000), 0.35).getHex(),
    hp: ["--hp-low", "--hp-mid", "--hp-high"].map(rgb),
    life: cs.getPropertyValue("--sky").trim(),
    wound: cs.getPropertyValue("--fx-wound").trim(),
    num: cs.getPropertyValue("--font-num"),
  };
}
/** 冒的字从中线到上沿有多高，连同往上飘的那一点。 */
const HEAD_TOP = 20;
/** 头上冒的字垫什么底色；得到状态用状态自己的颜色。 */
const BURST_PILL: Partial<Record<NonNullable<MapViewProps["bursts"]>[number]["kind"], string>> = { hurt: "rgba(196,44,36,0.95)", heal: "rgba(38,128,76,0.95)", tired: "rgba(154,106,28,0.95)", rest: "rgba(38,128,76,0.95)", come: "rgba(31,111,140,0.95)", gain: "rgba(74,79,85,0.95)", lose: "rgba(74,79,85,0.95)", down: "rgba(150,24,18,0.98)" };
/** 地块面的高度：板块贴图摆在这个高度，棋子底座从这里起。 */
const FLOOR = 0.03;

// ---------- 贴图和模型缓存（跨挂载复用，切回 2D 再切回来不用重下） ----------

const imgLoader = new THREE.ImageLoader();
// 图都在本站。three 默认按跨域取图，会多带一个请求头，浏览器就不认平面地图刚下好的那份，每张板块都要再下一遍。
delete (imgLoader as { crossOrigin?: string }).crossOrigin;
const texCache = new Map<string, THREE.Texture>();
/** 开着的桌面：图到了让它们补画。 */
const boards = new Set<Board3D>();
/** 图下载完要做的事：换掉先顶着的地板、顶面。 */
const texWaiters = new Map<THREE.Texture, (() => void)[]>();
function whenLoaded(tex: THREE.Texture, then: () => void) {
  if (tex.image) then();
  else texWaiters.set(tex, [...(texWaiters.get(tex) ?? []), then]);
}
function texture(url: string) {
  let t = texCache.get(url);
  if (!t) {
    // 和 TextureLoader 一样先给空贴图、图到了再填；网络断开时按 retryLater 再读几次。
    const tex = new THREE.Texture();
    const load = (attempt: number) =>
      imgLoader.load(
        url,
        (img) => {
          tex.image = img;
          tex.needsUpdate = true;
          const waiters = texWaiters.get(tex) ?? [];
          texWaiters.delete(tex);
          for (const then of waiters) then();
          for (const b of boards) b.wake();
        },
        undefined,
        () => retryLater(attempt, () => load(attempt + 1)),
      );
    load(0);
    t = tex;
    t.colorSpace = THREE.SRGBColorSpace;
    t.anisotropy = 8;
    texCache.set(url, t);
  }
  return t;
}

function canvasTexture(c: HTMLCanvasElement) {
  const t = new THREE.CanvasTexture(c);
  t.colorSpace = THREE.SRGBColorSpace;
  return t;
}

/** 没有图的圆片：底色加首字。 */
/** 没图时的顶面：底色加名字首字。w、h 是占格，画布按同样比例画，大单位的椭圆底座上字不变形。 */
function glyphFace(color: string, label: string, ink = iconInk(color), w = 1, h = 1) {
  const k = 128 / Math.min(w, h);
  const c = document.createElement("canvas");
  c.width = w * k;
  c.height = h * k;
  const g = c.getContext("2d")!;
  g.fillStyle = color;
  g.fillRect(0, 0, c.width, c.height);
  g.fillStyle = ink;
  g.font = "bold 64px -apple-system, 'PingFang SC', sans-serif";
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(label.slice(0, 1), c.width / 2, c.height / 2 + 4);
  return canvasTexture(c);
}

/** 没配图的标记的顶面：底色加通用图标，和平面视图共用一份路径（tokenIcons）。 */
function iconFace(color: string, d: string) {
  const c = document.createElement("canvas");
  c.width = c.height = 128;
  const g = c.getContext("2d")!;
  g.fillStyle = color;
  g.fillRect(0, 0, 128, 128);
  // 顶面是六边形，图标占中间六成，3D 里斜着看也认得出。
  g.translate(64 - 40, 64 - 40);
  g.scale(80 / 24, 80 / 24);
  g.strokeStyle = iconInk(color);
  g.lineWidth = 2.2;
  g.lineCap = "round";
  g.lineJoin = "round";
  g.stroke(new Path2D(d));
  return canvasTexture(c);
}

/**
 * 头顶小牌在屏幕上固定大小，不随镜头远近缩放；画布按 2 倍分辨率画。badgeUnit 是一个屏幕像素对应的缩放值，窗口大小变了重算。
 * userData.inv 抵掉所在组的缩放（同格叠放的棋子缩小了，头顶的字照样看得清）。
 */
let badgeUnit = 0.001;
function sizeBadge(s: THREE.Sprite) {
  const [w, h] = s.userData.px as [number, number];
  // zoom：棋子头顶的牌按镜头远近缩小的倍数（见 fitHuds），其他小牌没有。
  const k = badgeUnit * ((s.userData.inv as number | undefined) ?? 1) * ((s.userData.zoom as number | undefined) ?? 1);
  s.scale.set(w * k, h * k, 1);
}

/*
 * 棋子头顶：上面一条生命条（“5/10”，按比例填充），下面本方颜色圆里写编号、旁边一排身上状态的色点。
 * 贴图按画出来的内容共用：同样血量的生命条、同样的编号和状态只画一次，所有棋子共用一份材质。
 * 掉血、加状态时只给精灵换一份材质，不重画贴图、不重建模型。种类有限（生命上限 × 当前值、编号 × 阵营色 × 状态），缓存不清。
 * 精灵永远朝向镜头、不做深度测试，模型挡不住。
 */
const hudCache = new Map<string, THREE.SpriteMaterial>();
function hudMaterial(key: string, w: number, h: number, draw: (g: CanvasRenderingContext2D) => void) {
  key = `${ink.skin}/${key}`;
  let m = hudCache.get(key);
  if (!m) {
    const c = document.createElement("canvas");
    c.width = w;
    c.height = h;
    draw(c.getContext("2d")!);
    m = new THREE.SpriteMaterial({ map: canvasTexture(c), depthTest: false, sizeAttenuation: false });
    m.userData.px = [w / 2, h / 2];
    hudCache.set(key, m);
  }
  return m;
}

const HP_W = 100;
const HP_H = 28;
const TAG_H = 36;
/** 生命条离编号圆的间隔（屏幕像素）。 */
const HUD_GAP = 3;
/** 编号圆连同上面的生命条一共多高（屏幕像素，没缩小时）。 */
const LABEL_H = TAG_H / 2 + HUD_GAP + HP_H / 2;
/** 模型没加载完时先按这么高取景（格，连头顶的空）：大多数棋子差不多就这么高，加载完镜头不用再挪。 */
const HEAD_GUESS = 1.45;
/** 地图区不宽于这么多像素算手机；手机上默认镜头一格最多放到多大（像素）。 */
const NARROW = 600;
const PHONE_CELL = 48;
/** 战斗时镜头最近推到多近（一格边长是 1），和从头顶往下放低到几弧度。 */
const CLOSE_MIN = 5.5;
const CLOSE_TILT = 0.98;
/** 镜头停稳这么久才重新决定生命条摆哪：转镜头、缩放途中不换位置，免得来回跳。 */
const BAR_REST_MS = 200;
/** 底座前沿离格子中心多远（格）：生命条放在这里不会伸进前面一格。 */
const RIM = 0.36;

function hpBarMaterial(hp: number, max: number) {
  return hudMaterial(`hp:${hp}/${max}`, HP_W, HP_H, (g) => drawLife(g, 0, 0, hp, max));
}

/** 一条生命，棋子、标记物、门用同一种。x、y 是左上角。 */
function drawLife(g: CanvasRenderingContext2D, x: number, y: number, hp: number, max: number) {
  const ratio = max > 0 ? hp / max : 1;
  g.fillStyle = "rgba(10,14,19,0.88)";
  g.beginPath();
  g.roundRect(x, y, HP_W, HP_H, 7);
  g.fill();
  if (hp > 0) {
    g.fillStyle = hpBarColor(ratio, ink.hp);
    g.beginPath();
    g.roundRect(x + 3, y + 3, (HP_W - 6) * ratio, HP_H - 6, 5);
    g.fill();
  }
  g.font = `bold 20px ${ink.num}`;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.lineWidth = 4;
  g.strokeStyle = "rgba(0,0,0,0.8)";
  g.strokeText(`${hp}/${max}`, x + HP_W / 2, y + HP_H / 2 + 1);
  g.fillStyle = "#fff";
  g.fillText(`${hp}/${max}`, x + HP_W / 2, y + HP_H / 2 + 1);
}

/** 编号圆后面跟状态色点，再跟一个写标记总枚数的菱形（#276，和 2D 一样）；markers 为 0 不画。 */
function tagMaterial(no: string, seatColor: string, conds: string[], markers = 0, wounded = false) {
  const W = TAG_H + (conds.length ? 6 + conds.length * 18 : 0) + (markers ? 6 + 20 : 0) + (wounded ? 24 : 0);
  return hudMaterial(`tag:${no}|${seatColor}|${conds.join(",")}|${markers}|${wounded}`, W, TAG_H, (g) => {
    g.fillStyle = seatColor;
    g.beginPath();
    g.arc(TAG_H / 2, TAG_H / 2, TAG_H / 2 - 1, 0, Math.PI * 2);
    g.fill();
    g.lineWidth = 2;
    g.strokeStyle = "rgba(10,14,19,0.8)";
    g.stroke();
    g.fillStyle = "#fff";
    g.font = `bold 21px ${ink.num}`;
    g.textAlign = "center";
    g.textBaseline = "middle";
    g.fillText(no, TAG_H / 2, TAG_H / 2 + 1);
    conds.forEach((color, i) => {
      g.fillStyle = color;
      g.beginPath();
      g.arc(TAG_H + 6 + 9 + i * 18, TAG_H / 2, 7, 0, Math.PI * 2);
      g.fill();
      g.strokeStyle = "rgba(10,14,19,0.8)";
      g.stroke();
    });
    if (wounded) drawWound(g, TAG_H + (conds.length ? 6 + conds.length * 18 : 0) + 13, TAG_H / 2);
    if (markers) {
      const x = W - 10;
      const y = TAG_H / 2;
      g.beginPath();
      g.moveTo(x, y - 10);
      g.lineTo(x + 10, y);
      g.lineTo(x, y + 10);
      g.lineTo(x - 10, y);
      g.closePath();
      g.fillStyle = "#e8b14a";
      g.fill();
      g.strokeStyle = "rgba(10,14,19,0.8)";
      g.stroke();
      g.fillStyle = "#15130a";
      g.font = `bold 12px ${ink.num}`;
      g.fillText(String(markers), x, y + 1);
    }
  });
}

type Hud = { tag: THREE.Sprite; bar: THREE.Sprite };

/*
 * 换了皮，头顶只有一块小牌：贴着头顶一条细分段的生命，一组多枚的左边带编号，状态、标记和锁排在上面一行。
 * 剩余几点平时不写字，指到、选中、打得到的时候（hot）才写在上面。棋子放在 bar 里，tag 空着。
 */
type Plate = { hp: number; max: number; thing?: boolean; no?: string; seat?: string; conds?: string[]; wounded?: boolean; markers?: number; locked?: boolean };
/** 最高大约这么多（屏幕像素）：下面一行带编号，上面一行状态点。取景给它让位；写着点数的不跟着缩小，至少留 PLATE_HOT。 */
const PLATE_H = 30;
const PLATE_HOT = 28;
function plateMaterial(p: Plate, hot: boolean, room: number) {
  const text = hot && p.max > 0 ? `${p.hp}/${p.max}` : "";
  const conds = p.conds ?? [];
  const { font, box, tag, life } = plateRow(p.no ?? "", p.max > 0, room, hot);
  const low = p.no ? box : life ? 16 : 0;
  const extras = conds.length * 18 + (p.markers ? 24 : 0) + (p.locked ? 24 : 0) + (p.wounded ? 24 : 0);
  const high = text ? 34 : extras ? 24 : 0;
  const row = tag + life;
  const above = text.length * 17 + (text && extras ? 8 : 0) + extras;
  const [W, H] = [Math.max(row, above), low + high];
  if (!W) return null;
  return hudMaterial(`plate:${JSON.stringify(p)}|${hot}|${p.no ? room : 1}`, W, H, (g) => {
    g.textAlign = "center";
    g.textBaseline = "middle";
    let x = (W - row) / 2;
    if (p.no) {
      g.fillStyle = p.seat!;
      g.beginPath();
      g.roundRect(x, high, tag - 4, box, box / 5);
      g.fill();
      g.fillStyle = "#fff";
      g.font = `bold ${font}px ${ink.num}`;
      g.fillText(p.no, x + (tag - 4) / 2, high + box / 2 + 1);
      x += tag;
    }
    if (life) {
      const y = H - (low + 16) / 2;
      g.fillStyle = "rgba(8,14,16,0.86)";
      g.beginPath();
      g.roundRect(x, y, life, 16, 4);
      g.fill();
      // 分段多到画不清时，一段顶几点。
      const each = Math.ceil(p.max / Math.floor(life / 6));
      const n = Math.ceil(p.max / each);
      const w = (life - 6 + 2) / n;
      const lit = p.thing ? ink.life : hpBarColor(p.hp / p.max, ink.hp);
      for (let i = 0; i < n; i++) {
        const full = Math.min(1, Math.max(0, p.hp / each - i));
        g.fillStyle = "rgba(255,255,255,0.18)";
        g.fillRect(x + 3 + i * w, y + 4, w - 2, 8);
        g.fillStyle = lit;
        g.fillRect(x + 3 + i * w, y + 4, (w - 2) * full, 8);
      }
    }
    x = (W - above) / 2;
    const mid = high / 2;
    if (text) {
      g.font = `bold 30px ${ink.num}`;
      g.lineWidth = 6;
      g.lineJoin = "round";
      g.strokeStyle = "rgba(8,14,16,0.9)";
      g.strokeText(text, x + (text.length * 17) / 2, mid + 1);
      g.fillStyle = "#fff";
      g.fillText(text, x + (text.length * 17) / 2, mid + 1);
      x += text.length * 17 + 8;
    }
    g.lineWidth = 2;
    g.strokeStyle = "rgba(8,14,16,0.86)";
    if (p.locked) {
      drawLock(g, x + 11, mid - 1);
      x += 24;
    }
    if (p.wounded) {
      drawWound(g, x + 11, mid);
      x += 24;
    }
    for (const color of conds) {
      g.fillStyle = color;
      g.beginPath();
      g.arc(x + 9, mid, 7, 0, Math.PI * 2);
      g.fill();
      g.stroke();
      x += 18;
    }
    if (p.markers) {
      drawMarkers(g, x + 12, mid, 11, p.markers);
    }
  });
}

/** 换上这块小牌平时或热着的样子；没什么可画就藏起来。 */
function setPlate(s: THREE.Sprite, hot: boolean) {
  const plate = s.userData.plate as Plate;
  const room = (s.userData.room as number | undefined) ?? 1;
  const [m, rest] = [plateMaterial(plate, hot, room), plateMaterial(plate, false, room)];
  s.visible = m !== null;
  s.userData.hot = hot;
  // 平时多大：摆位置按它算，指一下不会把小牌挪走。
  s.userData.rest = rest?.userData.px ?? [0, 0];
  if (m) setHud(s, m, (s.userData.inv as number | undefined) ?? 1);
}

/** 写着字的小牌不跟着缩到看不清。 */
const plateZoom = (s: THREE.Sprite, widthPx: number) => (s.userData.hot ? Math.max(0.85, lifeZoom(widthPx)) : lifeZoom(widthPx));
/** 生命条现在的位置 [cx, cy, rim]（见 BarSpot），慢慢滑到 to。 */
type BarMove = { at: [number, number, number]; to: [number, number, number] };
/** 编号上面，平时就在这里。 */
const BAR_UP: BarMove["to"] = [0.5, -(TAG_H / 2 + HUD_GAP) / (HP_H / 2), 0];
/** 换了皮没有编号那一块，直接贴着头顶。 */
const PLATE_UP: BarMove["to"] = [0.5, 0, 0];

/** 底座朝镜头那一侧的前沿（棋子自己的坐标）。turn 是镜头绕竖轴转过的角度，镜头在 (sin, cos) 方向。 */
function rimOf(g: THREE.Object3D, turn: number): [number, number, number] {
  const [w, h] = g.userData.size as [number, number];
  const [sin, cos] = [Math.sin(turn), Math.cos(turn)];
  const r = RIM * Math.hypot(w * sin, h * cos);
  return [sin * r, 0.06, cos * r];
}

/** 头顶的两块精灵：材质来自共用缓存，所以标成 shared，清理棋子时不释放。 */
function hudSprite() {
  const s = new THREE.Sprite();
  s.userData.shared = true;
  s.renderOrder = 10;
  return s;
}

/** 换上当前内容对应的共用材质并按屏幕像素定大小；内容没变就只重算大小（叠放缩放可能变了）。 */
function setHud(s: THREE.Sprite, m: THREE.SpriteMaterial, inv: number) {
  if (s.material !== m) s.material = m;
  s.userData.px = m.userData.px;
  s.userData.inv = inv;
  sizeBadge(s);
}

/**
 * 和棋子同格（或被棋子带着）的标记：一块朝向镜头的六边形小图，画在棋子上面、编号和生命条下面。
 * 平放的圆片缩小以后被底座盖住，只露出几个像素。plain 是没配图时的顶面；ring 是外圈的颜色，没有就只描一道深色边。
 */
function cornerSprite(plain: THREE.CanvasTexture, color: string, image: string | null | undefined, ring: string | null) {
  const S = 128;
  const c = document.createElement("canvas");
  c.width = c.height = S;
  const g = c.getContext("2d")!;
  // 尖角朝上，和 2D 的标记一样。
  const hex = (r: number) => {
    g.beginPath();
    for (let i = 0; i < 6; i++) g.lineTo(S / 2 + r * Math.sin((i * Math.PI) / 3), S / 2 - r * Math.cos((i * Math.PI) / 3));
    g.closePath();
  };
  const paint = (face: CanvasImageSource, w: number, h: number) => {
    g.fillStyle = ring ?? "rgba(10,14,19,0.9)";
    hex(S / 2);
    g.fill();
    g.save();
    hex(S / 2 - (ring ? 14 : 8));
    g.clip();
    g.fillStyle = color;
    g.fillRect(0, 0, S, S);
    const k = S / Math.min(w, h);
    g.drawImage(face, (S - w * k) / 2, (S - h * k) / 2, w * k, h * k);
    g.restore();
  };
  paint(plain.image as HTMLCanvasElement, S, S);
  const map = canvasTexture(c);
  if (image) {
    const tex = texture(assetUrl(image));
    whenLoaded(tex, () => {
      const img = tex.image as HTMLImageElement;
      paint(img, img.width, img.height);
      map.needsUpdate = true;
    });
  }
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map, depthTest: false, sizeAttenuation: false }));
  s.renderOrder = 9;
  s.userData.hexagon = true;
  return s;
}

/** 大型棋子的转向钮（#252）：深色圆片加顺时针弯箭头，屏幕上固定大小；hot 是鼠标指着时的反色。 */
function rotateKnob(hot: boolean) {
  const S = 52;
  const c = document.createElement("canvas");
  c.width = c.height = S;
  const g = c.getContext("2d")!;
  const ink = hot ? "#101412" : "#5fc98b";
  g.fillStyle = hot ? "#5fc98b" : "rgba(16,20,18,0.88)";
  g.strokeStyle = "#5fc98b";
  g.lineWidth = 3;
  g.beginPath();
  g.arc(S / 2, S / 2, S / 2 - 2, 0, Math.PI * 2);
  g.fill();
  g.stroke();
  g.strokeStyle = g.fillStyle = ink;
  g.lineWidth = 3.5;
  g.beginPath();
  g.arc(S / 2, S / 2, 11, -Math.PI / 3, (Math.PI * 4) / 3);
  g.stroke();
  g.beginPath();
  g.moveTo(S / 2 - 1, S / 2 - 14);
  g.lineTo(S / 2 - 11, S / 2 - 13);
  g.lineTo(S / 2 - 6, S / 2 - 4);
  g.fill();
  const m = new THREE.SpriteMaterial({ map: canvasTexture(c), depthTest: false, sizeAttenuation: false });
  const s = new THREE.Sprite(m);
  s.userData.px = [S / 2, S / 2];
  sizeBadge(s);
  s.renderOrder = 11;
  return s;
}

/** 一把小锁，x、y 是正中。 */
function drawLock(g: CanvasRenderingContext2D, x: number, y: number) {
  g.strokeStyle = g.fillStyle = "#d8b169";
  g.lineWidth = 3.5;
  g.beginPath();
  g.arc(x, y - 3, 6, Math.PI, 0);
  g.stroke();
  g.beginPath();
  g.roundRect(x - 9, y - 4, 18, 14, 3);
  g.fill();
}

/** 负伤：红底一个“伤”字，和平面图上写的一样。 */
function drawWound(g: CanvasRenderingContext2D, x: number, y: number) {
  g.fillStyle = ink.wound;
  g.beginPath();
  g.roundRect(x - 11, y - 11, 22, 22, 4);
  g.fill();
  g.fillStyle = "#fff";
  g.font = `bold 17px ${ink.num}`;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText("伤", x, y + 1);
}

/** 写着标记总枚数的菱形，x、y 是正中，r 是半宽。 */
function drawMarkers(g: CanvasRenderingContext2D, x: number, y: number, r: number, n: number) {
  g.beginPath();
  g.moveTo(x, y - r);
  g.lineTo(x + r, y);
  g.lineTo(x, y + r);
  g.lineTo(x - r, y);
  g.closePath();
  g.fillStyle = "#e8b14a";
  g.fill();
  g.fillStyle = "#15130a";
  g.font = `bold ${r + 3}px ${ink.num}`;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(String(n), x, y + 1);
}

/** 门和标记物头上的小牌：锁着画一把锁，可攻击画生命条（和棋子的同一种，只有它时不加底框）。scale 是所在组的缩放，小牌照样按屏幕像素大小显示。 */
function objectBadge(locked: boolean, hp: number | null, max: number, scale = 1, markers = 0) {
  if (ink.skin) {
    const s = hudSprite();
    s.userData.plate = { hp: hp ?? 0, max: hp === null ? 0 : max, thing: true, locked, markers } satisfies Plate;
    s.userData.inv = 1 / scale;
    s.userData.life = true;
    s.center.set(0.5, 0);
    setPlate(s, false);
    return s;
  }
  const bare = hp !== null && !locked && !markers;
  const H = bare ? HP_H : 40;
  // 从左到右：锁、生命条、标记总枚数（#421，琥珀色菱形，和棋子头顶的一样）；有哪样画哪样。
  const lifeX = bare ? 0 : 6 + (locked ? 32 : 0);
  const lifeW = hp === null ? 0 : HP_W;
  const markerX = lifeX + lifeW + 17;
  const W = bare ? HP_W : 12 + (locked ? 32 : 0) + lifeW + (markers ? 32 : 0);
  const c = document.createElement("canvas");
  c.width = W;
  c.height = H;
  const g = c.getContext("2d")!;
  if (!bare) {
    g.fillStyle = "rgba(10,14,19,0.86)";
    g.beginPath();
    g.roundRect(0, 0, W, H, H / 2);
    g.fill();
  }
  if (locked) {
    drawLock(g, 4 + 17, 20);
  }
  if (hp !== null) drawLife(g, lifeX, (H - HP_H) / 2, hp, max);
  if (markers) drawMarkers(g, markerX, H / 2, 13, markers);
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: canvasTexture(c), depthTest: false, sizeAttenuation: false }));
  s.userData.px = [W / 2 / scale, H / 2 / scale];
  s.userData.life = hp !== null;
  sizeBadge(s);
  s.center.set(0.5, 0);
  s.renderOrder = 10;
  return s;
}

/**
 * 地图上一小块屏幕上固定大小的字：已选落点的序号（pill 给底色）、倒下棋子的名字（白字描黑边，和 2D 一样）。
 * 画布按 2 倍分辨率画；不做深度测试，模型挡不住。
 */
function textSprite(text: string, pill?: string) {
  const H = 40;
  const font = "bold 24px -apple-system, 'PingFang SC', sans-serif";
  const c = document.createElement("canvas");
  let g = c.getContext("2d")!;
  g.font = font;
  const W = Math.max(H, Math.ceil(g.measureText(text).width) + 16);
  c.width = W;
  c.height = H;
  // 改了画布尺寸，上下文的设置会清空，重拿一次。
  g = c.getContext("2d")!;
  g.font = font;
  g.textAlign = "center";
  g.textBaseline = "middle";
  if (pill) {
    g.fillStyle = pill;
    g.beginPath();
    g.roundRect(0, 0, W, H, H / 2);
    g.fill();
  } else {
    g.lineWidth = 6;
    g.lineJoin = "round";
    g.strokeStyle = "rgba(0,0,0,0.85)";
    g.strokeText(text, W / 2, H / 2 + 1);
  }
  g.fillStyle = "#fff";
  g.fillText(text, W / 2, H / 2 + 1);
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: canvasTexture(c), depthTest: false, sizeAttenuation: false }));
  s.userData.px = [W / 2, H / 2];
  sizeBadge(s);
  s.renderOrder = 11;
  return s;
}

const CELL_PLANE = new THREE.PlaneGeometry(1, 1);
/** 贴着地面的一格，几何体和材质都是共用的，清图层时不释放。 */
function decal(x: number, y: number, mat: THREE.Material, lift: number) {
  const m = new THREE.Mesh(CELL_PLANE, mat);
  m.userData.shared = true;
  m.rotation.x = -Math.PI / 2;
  m.position.set(x + 0.5, lift, y + 0.5);
  return m;
}

let hatch: THREE.MeshBasicMaterial | undefined;
/** 困难地形的斜纹：一格接一格能对上。 */
function hatched(x: number, y: number) {
  if (!hatch) {
    const c = document.createElement("canvas");
    c.width = c.height = 128;
    const g = c.getContext("2d")!;
    g.strokeStyle = "rgba(232,177,74,0.6)";
    g.lineWidth = 7;
    for (let i = -128; i <= 256; i += 32) {
      g.beginPath();
      g.moveTo(i - 8, 136);
      g.lineTo(i + 136, -8);
      g.stroke();
    }
    hatch = new THREE.MeshBasicMaterial({ map: canvasTexture(c), transparent: true, depthWrite: false });
  }
  return decal(x, y, hatch, 0.042);
}

const noteMats = new Map<string, THREE.MeshBasicMaterial>();
/** 写在地上的一格字：右下角是花费，左上角一行一句多花的。同样的字只画一次；转镜头时由 fitHuds 转正。 */
function cellNote(x: number, y: number, cost: string | null, tags: string[]) {
  const key = [cost ?? "", ...tags].join("|");
  let mat = noteMats.get(key);
  if (!mat) {
    const c = document.createElement("canvas");
    c.width = c.height = 192;
    const g = c.getContext("2d")!;
    g.lineJoin = "round";
    g.strokeStyle = "rgba(0,0,0,0.85)";
    const write = (text: string, px: number, py: number, size: number, color: string) => {
      g.font = `bold ${size}px 'DIN Alternate', -apple-system, 'PingFang SC', sans-serif`;
      g.lineWidth = size / 4;
      g.strokeText(text, px, py);
      g.fillStyle = color;
      g.fillText(text, px, py);
    };
    tags.forEach((t, i) => write(t, 12, 56 + i * 52, 48, "#ffd27a"));
    g.textAlign = "right";
    if (cost) write(cost, 174, 172, 58, "#dff7ee");
    mat = new THREE.MeshBasicMaterial({ map: canvasTexture(c), transparent: true, depthWrite: false });
    noteMats.set(key, mat);
  }
  const m = decal(x, y, mat, 0.056);
  m.userData.note = true;
  return m;
}

function flatSquare(x: number, y: number, w: number, h: number, color: THREE.ColorRepresentation, opacity: number, lift: number) {
  const m = new THREE.Mesh(new THREE.PlaneGeometry(w, h), new THREE.MeshBasicMaterial({ color, transparent: true, opacity, depthWrite: false }));
  m.rotation.x = -Math.PI / 2;
  m.position.set(x + w / 2, lift, y + h / 2);
  return m;
}

/** 投在格子上的框：四角加粗、中间一层淡光。能走的格子一次几十个，形状和材质共用。 */
const frameGeo = new THREE.PlaneGeometry(1, 1).rotateX(-Math.PI / 2);
const frameMats = new Map<string, THREE.MeshBasicMaterial>();
let frameFace: THREE.Texture | null = null;
function framedCell(x: number, y: number, color: number, opacity: number) {
  const key = `${color} ${opacity}`;
  let mat = frameMats.get(key);
  if (!mat) {
    if (!frameFace) {
      const c = document.createElement("canvas");
      c.width = c.height = 128;
      const g = c.getContext("2d")!;
      g.fillStyle = "rgba(255,255,255,0.22)";
      g.fillRect(11, 11, 106, 106);
      g.strokeStyle = "rgba(255,255,255,0.45)";
      g.lineWidth = 2;
      g.strokeRect(12, 12, 104, 104);
      g.strokeStyle = "#fff";
      g.lineWidth = 7;
      for (const [px, py, dx, dy] of [[13, 13, 1, 1], [115, 13, -1, 1], [13, 115, 1, -1], [115, 115, -1, -1]]) {
        g.beginPath();
        g.moveTo(px + dx * 30, py);
        g.lineTo(px, py);
        g.lineTo(px, py + dy * 30);
        g.stroke();
      }
      frameFace = canvasTexture(c);
    }
    mat = new THREE.MeshBasicMaterial({ map: frameFace, color, transparent: true, opacity, depthWrite: false });
    frameMats.set(key, mat);
  }
  const m = new THREE.Mesh(frameGeo, mat);
  m.userData.shared = true;
  m.position.set(x + 0.5, 0.05, y + 0.5);
  return m;
}

/**
 * 棋子、标记的顶面：图没下载完先用 stand（底色加首字）顶着，到了再换上。空贴图画出来是黑的，像坏了。
 */
function setFace(top: THREE.MeshStandardMaterial, url: string, stand: () => THREE.Texture, face = (t: THREE.Texture) => t) {
  const tex = texture(url);
  if (!tex.image) top.map = stand();
  whenLoaded(tex, () => {
    top.map?.dispose();
    top.map = face(tex);
  });
}

/** 两点之间的一根细圆管（WebGL 的线宽固定 1 像素，视线线太细看不清）。 */
/**
 * 大单位底座是椭圆，方图直接贴会被拉长；裁掉长边方向以外的部分（像 CSS 的 cover）。
 * 贴图缓存是共用的，要裁就复制一份（共用同一张图片，不多占内存）。
 */
function coverFace(tex: THREE.Texture, w: number, h: number) {
  if (w === h) return tex;
  const t = tex.clone();
  // 转 90° 之后贴图的 u 沿东西、v 沿南北。
  if (w > h) {
    t.repeat.set(1, h / w);
    t.offset.set(0, (1 - h / w) / 2);
  } else {
    t.repeat.set(w / h, 1);
    t.offset.set((1 - w / h) / 2, 0);
  }
  t.userData.cover = true;
  return t;
}

/** 两点之间的细管。onTop 时画在所有东西上面（视线线不能被棋子挡住）。 */
function tube(a: THREE.Vector3, b: THREE.Vector3, radius: number, color: number, onTop = false) {
  const len = a.distanceTo(b);
  const m = new THREE.Mesh(new THREE.CylinderGeometry(radius, radius, len, 8), new THREE.MeshBasicMaterial({ color, depthTest: !onTop, transparent: onTop }));
  m.position.copy(a).add(b).multiplyScalar(0.5);
  m.quaternion.setFromUnitVectors(new THREE.Vector3(0, 1, 0), b.clone().sub(a).normalize());
  if (onTop) m.renderOrder = 9;
  return m;
}

/** 桌子伸到顶上那排仪表底下就暗下去，仪表上的字才压得住。按屏幕高低算，转了视角也一样；shade 见 Board3D，deep 是最多压掉几成。 */
function dimUnderHud(m: THREE.Material, shade: { value: THREE.Vector2 }, deep: string) {
  m.onBeforeCompile = (s) => {
    s.uniforms.shade = shade;
    const end = "#include <dithering_fragment>";
    s.fragmentShader = "uniform vec2 shade;\n" + s.fragmentShader.replace(end, `${end}\ngl_FragColor.rgb *= 1.0 - ${deep} * smoothstep(shade.x, shade.y, gl_FragCoord.y);`);
  };
  return m;
}

/** 断成四段的圈，平放之前是立着的。 */
function broken(ring: THREE.Group, r: number, paint: THREE.Material) {
  for (let i = 0; i < 4; i++) ring.add(new THREE.Mesh(new THREE.RingGeometry(r * 1.1, r * 1.26, 16, 1, (i * Math.PI) / 2 - 0.5, 1), paint));
}

/** 断成一截一截的管子：每截 0.18 格、间隔 0.1 格，一条边上三四截。 */
function dashedTube(group: THREE.Object3D, x1: number, y1: number, x2: number, y2: number, lift: number, radius: number, color: number) {
  const len = Math.hypot(x2 - x1, y2 - y1);
  const ux = (x2 - x1) / len;
  const uy = (y2 - y1) / len;
  for (let a = 0; a < len; a += 0.28) {
    const b = Math.min(len, a + 0.18);
    group.add(tube(new THREE.Vector3(x1 + ux * a, lift, y1 + uy * a), new THREE.Vector3(x1 + ux * b, lift, y1 + uy * b), radius, color));
  }
}

/**
 * 地上的一段虚线：沿 (x1,y1)→(x2,y2) 铺一串细长条（WebGL 的线宽固定 1 像素）。
 * onTop 时不做深度测试，被墙挡着也画在上面。
 */
function dashes(group: THREE.Object3D, x1: number, y1: number, x2: number, y2: number, t: number, dash: number, gap: number, lift: number, onTop: boolean, color: THREE.ColorRepresentation = ink.hint) {
  const len = Math.hypot(x2 - x1, y2 - y1);
  if (len === 0) return;
  const ux = (x2 - x1) / len;
  const uy = (y2 - y1) / len;
  for (let a = 0; a < len; a += dash + gap) {
    const b = Math.min(len, a + dash);
    const m = flatSquare(-(b - a) / 2, -t / 2, b - a, t, color, 0.85, lift);
    // flatSquare 是贴地的横条，转到线段方向再挪到这一截的中点。
    m.rotation.z = -Math.atan2(uy, ux);
    m.position.set(x1 + ux * (a + b) / 2, lift, y1 + uy * (a + b) / 2);
    const mat = m.material as THREE.MeshBasicMaterial;
    if (onTop) {
      mat.depthTest = false;
      m.renderOrder = 8;
    }
    group.add(m);
  }
}

/** 一块地的四条边。 */
const outline = ({ x, y, w, h }: { x: number; y: number; w: number; h: number }): [number, number, number, number][] => [[x, y, x + w, y], [x + w, y, x + w, y + h], [x + w, y + h, x, y + h], [x, y + h, x, y]];

/** 提示的透明底：只接射线（悬停显示说明），不画出来。 */
function hintHit(m: THREE.Mesh, text: string) {
  m.userData.hint = text;
  return m;
}

/**
 * 棋子和标记物的点击范围：一个不可见的圆柱，罩住底座和模型。
 * 只对它做射线检测，不碰高面数的模型本身：几十个模型时鼠标移动也不卡，点模型的缝隙也算点中。
 */
const hitGeo = new THREE.CylinderGeometry(1, 1, 1, 16);
const hitMat = new THREE.MeshBasicMaterial({ visible: false });
function hitBox(group: THREE.Group, rx: number, rz: number, height: number) {
  const m = new THREE.Mesh(hitGeo, hitMat);
  m.userData.shared = true;
  m.scale.set(rx, height, rz);
  m.position.y = height / 2;
  group.userData.hit = m;
  group.add(m);
  return m;
}

/** 清掉一组物体并释放它们自己建的几何体和材质；模型克隆共用缓存里的几何体，不动。 */
function clearGroup(group: THREE.Object3D) {
  for (const child of [...group.children]) {
    child.traverse((o) => {
      const m = o as THREE.Mesh;
      if (m.geometry && !isShared(o)) m.geometry.dispose();
      const mats = (m as THREE.Mesh).material;
      if (mats && !isShared(o))
        for (const mat of Array.isArray(mats) ? mats : [mats]) {
          // 缓存里的贴图（板块、单位图）留着复用，只释放画布贴图和裁剪用的副本。
          const map = (mat as THREE.MeshBasicMaterial).map;
          if (map && ((map as THREE.CanvasTexture).isCanvasTexture || map.userData.cover)) map.dispose();
          mat.dispose();
        }
    });
    group.remove(child);
  }
}
/** 收桌时放掉各样共用的材质：three 在材质上记着画过它的渲染器，不放的话，退了桌渲染器还被它拽着。下次进来照样现画。 */
function dropPaints() {
  for (const cache of [hudCache, noteMats, frameMats]) {
    for (const m of cache.values()) m.dispose();
    cache.clear();
  }
  hatch?.dispose();
  hatch = undefined;
}
function isShared(o: THREE.Object3D) {
  for (let p: THREE.Object3D | null = o; p; p = p.parent) if (p.userData.shared) return true;
  return false;
}

// ---------- 场景 ----------

type Latest = { current: MapViewProps };

class Board3D {
  private renderer: THREE.WebGLRenderer;
  private scene = new THREE.Scene();
  private camera = new THREE.PerspectiveCamera(32, 1, 0.1, 400);
  private controls: OrbitControls;
  private sun = new THREE.DirectionalLight(0xfff3e0, 1.25);
  /**
   * 换了皮多打两盏灯，跟着镜头转：正面一盏照亮朝着玩家的那一面，背后一盏冷光勾出轮廓，人才看得清脸和枪。
   * 两盏都放得低，平躺的地图只沾到一点。不投影子。
   */
  private front = new THREE.DirectionalLight(0xfff6ea, 5);
  private rim = new THREE.DirectionalLight(0x9fd2ea, 2.8);
  private mapLayer = new THREE.Group();
  private doorLayer = new THREE.Group();
  /** 门上的锁和生命小牌，单独一层：伤害变了只换小牌，不重建地图。 */
  private doorBadgeLayer = new THREE.Group();
  private overlayLayer = new THREE.Group();
  private pieceLayer = new THREE.Group();
  private markLayer = new THREE.Group();
  /** 待选里带坐标的格子（攻击目标、视线起点这类）：指着状态条上的选项时只重画这一层。 */
  private choiceLayer = new THREE.Group();
  /** 逐枚放置已选的落点（带序号）和刚倒下的棋子（红叉加名字），各自一层，和待选框互不清掉。 */
  private pickLayer = new THREE.Group();
  /** 对方刚才走的路和打的人，和 2D 画同一份数据。 */
  private foeLayer = new THREE.Group();
  /** 指着的落点：花几点，从那里打得到谁。 */
  private noteLayer = new THREE.Group();
  private strikeLayer = new THREE.Group();
  /** 出手和落点的形状，新画面、新的演法才有。 */
  private fx: MapFx | null = null;
  private bodies: BodyMarks | null = null;
  /** 掉血数字、落下去的门板：放完就清。burst（冒字）和 lit（门、闪光）记已经放过的，接着来的一步带着它也不重放；单子里没有了的就忘掉。 */
  private burstLayer = new THREE.Group();
  private burst = new Set<string>();
  private lit = new Set<string>();
  /** 正在滑动或落下的棋子：离现在的位置还差多少（开始时的差）。 */
  /** 正在走的路：drop 是从多高落下来（刚上场的）。 */
  private slides = new Map<string, Slide & { start: number; drop: number }>();
  /** 自己刚拖过去的那枚，不再滑一遍。 */
  private dropped: string | null = null;
  /** 鼠标停在哪一格，只在挑落点时记。 */
  private over: [number, number] | null = null;
  /** 地形和通行例外提示（#184）：淡紫虚线，透明的底接住悬停好显示说明。 */
  private hintLayer = new THREE.Group();
  /** 拖着正在行动的棋子时走过的路线。 */
  private trailLayer = new THREE.Group();
  private walkLayer = new THREE.Group();
  /** 大型棋子的转向落点：每个一圈底座框、一块指着时才亮的底色和一个转向钮（#252）。 */
  private rotateLayer = new THREE.Group();
  private rotateFill = new Map<string, THREE.Mesh>();
  private rotateHot: string | null = null;
  /** 英雄放门、开门（#768）：起始边的虚线和点击条、能打开的门的亮边；指着起始边时整扇门立一块亮色门板（slotPreview）。 */
  private doorPickLayer = new THREE.Group();
  private slotPreview = new THREE.Group();
  private slotHot: string | null = null;
  private slotSpan = 1;
  private zoneLayer = new THREE.Group();
  /** 场景区域（#1089）：米白点线圈出范围，名字压在上沿，和 2D 一样。 */
  private regionLayer = new THREE.Group();
  private pingLayer = new THREE.Group();
  private pieces = new Map<string, THREE.Group>();
  private pieceKeys = new Map<string, string>();
  private pingStart = new Map<number, number>();
  private ghost: THREE.Mesh;
  private ray = new THREE.Raycaster();
  private groundPlane = new THREE.Plane(new THREE.Vector3(0, 1, 0), 0);
  private ro: ResizeObserver;
  /** 玩家动过镜头没有；没动过时窗口大小一变就重新取景，动过就不打扰。 */
  private viewTouched = false;
  /** 画布高（CSS 像素），fitHuds 换算一格在屏幕上多大用。 */
  private viewHeight = 1;
  /** 镜头或盘面变过，生命条的位置要重新决定（placeBars）；镜头还在动就等它停稳。 */
  private barsStale = true;
  private cameraMovedAt = 0;
  private lastFrame = 0;
  /** 排着的那一帧；more 是画完它还要再画几帧，歇着时是 -1。 */
  private raf = 0;
  private more = 0;
  /** 什么时候歇醒的，这一回还能让几次停顿。 */
  private wokeAt = 0;
  private spare = 0;
  private gone = false;
  /** 生命条还在滑。 */
  private barsSliding = false;
  /** 棋子和物件的模型在这张桌上用的材质（cloneModel）。 */
  private paints = new Map<THREE.Material, THREE.Material>();
  /** 状态条本身的下沿（像素，见 MapViewProps.hudSpace），默认镜头把整图放在它下面。 */
  private hudSpace = 0;
  /** 状态条连同展开的待选区的下沿（像素，见 MapViewProps.topInset）。 */
  private topInset = 0;
  /** 底下被底座常占、左右让给小窗的像素（见 MapViewProps.bottomInset、sideInset）。 */
  private bottomInset = 0;
  private sideInset = 0;
  /** 默认镜头上次给顶上留了多少像素，镜头摆在哪（frameMap）。 */
  private fitted = 0;
  private placed: Placed = { distance: Infinity, raise: 0 };
  /** 上次取景框住的是哪一块；tiny 是整张放进来看不清棋子，close 是这次只取了一块。whole 是玩家点了按钮要看整张，spread 是要露出来的格子散得一块装不下（和 2D 一样）。 */
  private framed = { b: { x: 0, y: 0, w: 0, h: 0 }, tiny: false, close: false };
  private whole = false;
  private spread = false;
  private span: { x: number; y: number }[] = [];
  /** 换人行动后还没把让位时缩小的整图放回来。 */
  private turnKey = "";
  private regrow = false;
  private settled = false;
  private homeKey = "";
  /** 最近一次要露出来的格子（见 reveal）：窗口一变镜头自动复位时，接着再让一次，免得复位把它们又挪回骰卡底下。 */
  private revealing: { cells: { x: number; y: number }[]; topInset: number; covers: () => Cover[] } | null = null;
  /** 切过来时要留在画面里的格子（见 keep）：模型到了、状态条变高，镜头自己重摆时接着留着；换人行动、走动过就不管了。 */
  private kept: { cells: { x: number; y: number }[]; covers: () => Cover[] } | null = null;
  private down: {
    x: number;
    y: number;
    pick: Pick | null;
    moved: boolean;
    /** 按住看过资料了，松手不再算点。 */
    held?: boolean;
    cell: [number, number] | null;
    /** 记路线时（和 2D 一样只给正在花移动点的单格棋子）：原来的格子、走过的每一步、鼠标真正走到过格子中间的格。 */
    from?: [number, number];
    route?: [number, number][];
    firm?: Set<string>;
  } | null = null;
  private hoverQueued = false;
  private mapKey = "";
  private map: MapDef | null = null;
  /** 换皮时垫在地图底下的全息台，跟着地图露出来的范围长大。 */
  private deck = new THREE.Group();
  private deckKey = "";
  /** 从画布底往上数到多高开始变暗、到多高最暗（设备像素）。仪表的大小是定死的，按离顶多少像素算。 */
  private shade = { value: new THREE.Vector2() };
  /** 从侧栏备战区拖棋子进来时，React 外壳打开这个开关，部署区跟着显示。 */
  externalDrag = false;
  private stack = new Map<string, { dx: number; dy: number; s: number }>();

  constructor(
    private box: HTMLDivElement,
    private latest: Latest,
  ) {
    this.renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    this.renderer.shadowMap.autoUpdate = false;
    box.appendChild(this.renderer.domElement);

    ink = readInk(box);
    this.scene.add(ink.skin ? new THREE.HemisphereLight(0xd4e6ef, 0x1c2a30, 0.72) : new THREE.HemisphereLight(0xdfe8ff, 0x2a2622, 0.55));
    if (ink.skin) {
      this.sun.color.set(0xf4f7ff);
      this.scene.add(this.front, this.rim);
    }
    this.scene.add(this.deck);
    this.sun.castShadow = true;
    this.sun.shadow.mapSize.set(2048, 2048);
    this.sun.shadow.bias = -0.0004;
    this.sun.shadow.normalBias = 0.02;
    this.mapLayer.add(this.doorLayer);
    if (ink.skin) this.bodies = new BodyMarks(box);
    if (ink.skin && moving()) this.scene.add((this.fx = new MapFx(box)).root);
    this.scene.add(this.sun, this.sun.target, this.mapLayer, this.overlayLayer, this.zoneLayer, this.regionLayer, this.pieceLayer, this.doorBadgeLayer, this.markLayer, this.choiceLayer, this.pickLayer, this.foeLayer, this.noteLayer, this.strikeLayer, this.burstLayer, this.rotateLayer, this.doorPickLayer, this.slotPreview, this.pingLayer, this.hintLayer, this.trailLayer, this.walkLayer);

    this.ghost = flatSquare(0, 0, 1, 1, ink.accent, 0.4, 0.06);
    this.ghost.visible = false;
    this.scene.add(this.ghost);

    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.screenSpacePanning = false;
    // 左键配 Shift、Ctrl 或 ⌘ 时 OrbitControls 自己换成旋转，这是不用右键转视角的主要办法。
    this.controls.mouseButtons = { LEFT: THREE.MOUSE.PAN, MIDDLE: THREE.MOUSE.DOLLY, RIGHT: THREE.MOUSE.ROTATE };
    this.controls.maxPolarAngle = 1.25;
    this.controls.zoomToCursor = true;
    this.controls.minDistance = 3;
    this.controls.maxDistance = 90;
    this.controls.addEventListener("start", () => {
      this.calm = { touched: this.viewTouched, gliding: this.gliding };
      this.viewTouched = true;
      this.gliding = null;
    });
    this.controls.addEventListener("change", () => {
      this.barsStale = true;
      this.cameraMovedAt = performance.now();
      this.keepNear();
      this.wake();
    });

    // 捕获阶段先于 OrbitControls 拿到按下事件：点在棋子或门上就暂停镜头，改成拖棋子或点门。
    box.addEventListener("pointerdown", this.onDown, { capture: true });
    box.addEventListener("pointermove", this.onMove);
    box.addEventListener("pointerup", this.onUp);
    box.addEventListener("pointerleave", this.onLeave);
    box.addEventListener("wheel", this.onZoom, { passive: true });
    box.addEventListener("lostpointercapture", this.onLost);
    box.addEventListener("contextmenu", this.onContext);

    this.ro = new ResizeObserver(() => this.resize());
    this.ro.observe(box);
    this.resize();
    // 切到后台、显卡环境重建以后，画布可能是空的。
    document.addEventListener("visibilitychange", this.repaint);
    this.renderer.domElement.addEventListener("webglcontextrestored", this.repaint);
    boards.add(this);
  }

  dispose() {
    clearTimeout(this.holding);
    this.gone = true;
    cancelAnimationFrame(this.raf);
    document.removeEventListener("visibilitychange", this.repaint);
    boards.delete(this);
    this.ro.disconnect();
    this.controls.dispose();
    this.box.removeEventListener("pointerdown", this.onDown, { capture: true });
    this.box.removeEventListener("pointermove", this.onMove);
    this.box.removeEventListener("pointerup", this.onUp);
    this.box.removeEventListener("pointerleave", this.onLeave);
    this.box.removeEventListener("wheel", this.onZoom);
    this.box.removeEventListener("lostpointercapture", this.onLost);
    this.box.removeEventListener("contextmenu", this.onContext);
    for (const layer of [this.deck, this.mapLayer, this.overlayLayer, this.zoneLayer, this.regionLayer, this.pieceLayer, this.doorBadgeLayer, this.markLayer, this.choiceLayer, this.pickLayer, this.foeLayer, this.noteLayer, this.strikeLayer, this.burstLayer, this.rotateLayer, this.doorPickLayer, this.slotPreview, this.pingLayer, this.hintLayer, this.trailLayer, this.walkLayer])
      clearGroup(layer);
    this.fx?.dispose();
    this.bodies?.dispose();
    for (const m of this.paints.values()) m.dispose();
    dropPaints();
    this.renderer.dispose();
    this.renderer.domElement.remove();
  }

  private onContext = (e: Event) => e.preventDefault();

  /** 按下之前镜头的样子。没拖动就松手不算转过镜头：看完资料、点完格子，棋盘照旧自己摆正。 */
  private calm: { touched: boolean; gliding: Board3D["gliding"] } | null = null;
  private stayPut() {
    if (!this.calm) return;
    this.viewTouched = this.calm.touched;
    this.gliding = this.calm.gliding;
    this.calm = null;
  }

  /** 镜头正在滑过去：两头的位置和对准点。 */
  private gliding: { start: number; from: [THREE.Vector3, THREE.Vector3]; to: [THREE.Vector3, THREE.Vector3] } | null = null;

  /** 先让 move 把镜头摆到位，再退回原处慢慢滑过去；玩家一动镜头就停在半路。 */
  private glide(move: () => void) {
    this.wake();
    const spot = (): [THREE.Vector3, THREE.Vector3] => [this.camera.position.clone(), this.controls.target.clone()];
    const from = spot();
    move();
    const to = spot();
    if (reducedMotion() || from[1].distanceTo(to[1]) < 0.01) return;
    this.gliding = { start: performance.now(), from, to };
    this.stepGlide(performance.now());
  }

  /** 正滑着就直接摆到要滑到的地方，接着再挪才不会停在半路。 */
  private land() {
    if (this.gliding) {
      this.camera.position.copy(this.gliding.to[0]);
      this.controls.target.copy(this.gliding.to[1]);
    }
    this.gliding = null;
  }

  /** 正推近看着的几格，和推近以前镜头在哪。推近着的时候别的取景都先放着。 */
  private duel: { x: number; y: number }[] | null = null;
  private before: [THREE.Vector3, THREE.Vector3] | null = null;
  get near() {
    return this.before !== null;
  }

  /**
   * 战斗时推近到交战双方之间，两边都在屏幕上方，下面留给战斗画面。传 null 就退回原来的地方，
   * 再由 after 把这期间没顾上的取景补一遍。
   */
  closeUp(pair: { x: number; y: number }[] | null, after?: () => void) {
    this.duel = pair;
    if (!pair) {
      const back = this.before;
      this.before = null;
      if (!back) return after?.();
      return this.glide(() => {
        this.camera.position.copy(back[0]);
        this.controls.target.copy(back[1]);
        after?.();
        this.land();
      });
    }
    // 刚进房间、还没量到地图区多大：量到了 resetView 会直接摆近。
    if (this.viewHeight <= 1) return;
    this.land();
    this.before ??= [this.camera.position.clone(), this.controls.target.clone()];
    this.glide(() => this.closeIn(pair));
  }

  private closeIn(pair: { x: number; y: number }[]) {
    const { x0, x1, y0, y1 } = spanOf(pair);
    // 朝向不变，放低一点看，棋子才立得起来。
    const away = new THREE.Spherical().setFromVector3(this.camera.position.clone().sub(this.controls.target));
    away.phi = Math.max(away.phi, CLOSE_TILT);
    const r = this.box.getBoundingClientRect();
    const { lid, floor, x } = duelSpot(pair, r.width, r.height, cardsBottom(r));
    // 两边横着最多占六成宽，往左让了的以不出屏幕为限；竖着占四成高。头顶的血条伸出去了就退一点，本来就更近的不往外退。
    const fit = Math.max((x1 - x0 + 1) / (2 * Math.min(0.6, 2 * x) * this.tan * this.camera.aspect), ((y1 - y0 + 1) * Math.cos(away.phi)) / (0.8 * this.tan));
    const mid = new THREE.Vector3((x0 + x1) / 2, 0, (y0 + y1) / 2);
    const far = away.radius;
    // 两边的中点先放在 eye 那一高，头顶的血条伸到 lid 以上就往下挪，最多挪到 low，还不够才退远。
    const [eye, low] = [lid + (floor - lid) * 0.6, lid + (floor - lid) * 0.85];
    for (let near = Math.max(CLOSE_MIN, fit); ; near *= 1.08) {
      away.radius = Math.min(far, near);
      let short = 0;
      for (const y of [eye, low]) {
        this.controls.target.copy(mid);
        this.camera.position.copy(mid).add(new THREE.Vector3().setFromSpherical(away));
        this.camera.lookAt(mid);
        this.camera.updateMatrixWorld();
        const at = this.groundAt({ clientX: r.left + r.width * x, clientY: r.top + r.height * Math.min(y, eye + short) });
        if (!at) return;
        const shift = mid.clone().sub(new THREE.Vector3(at[0], 0, at[1]));
        this.camera.position.add(shift);
        this.controls.target.add(shift);
        this.camera.updateMatrixWorld();
        const cell = this.cellPx();
        const tops = pair.flatMap((p) => this.heads({ x: p.x, y: p.y, w: 1, h: 1 }).map((h) => ((1 - new THREE.Vector3(p.x + 0.5, h.y, p.y + 0.5 + h.z).project(this.camera).y) / 2) * r.height - h.label(cell)));
        short = lid - Math.min(...tops) / r.height;
        // 挪过以后差一两个像素不算。
        if (short <= 0.004) return;
      }
      if (near >= far) return;
    }
  }

  private stepGlide(now: number) {
    const g = this.gliding;
    if (!g) return;
    const p = Math.min(1, Math.max(0, (now - g.start) / (moving() ? 300 : 420)));
    const e = p * p * (3 - 2 * p);
    this.camera.position.lerpVectors(g.from[0], g.to[0], e);
    this.controls.target.lerpVectors(g.from[1], g.to[1], e);
    if (p === 1) this.gliding = null;
  }

  /**
   * 没有东西在变就一帧也不画：读牌、等对方的时候显卡歇着。改了画面的地方都要叫一声，还在动的由 frame 自己接着要。
   * React 每更新一次会叫一声（见外壳最后那条），别处叫的是不经过它的：指针、镜头、窗口变大小、晚到的图和模型。
   * 一声画两帧：小牌多大、地上的字让不让开，要照上一帧摆好的算。
   */
  wake() {
    // 歇着的那段不算时间，生命条才照旧慢慢滑过去，不会一下跳到位。
    if (this.more < 0) {
      this.lastFrame = this.wokeAt = performance.now();
      this.spare = 3;
    }
    this.more = 1;
    if (!this.gone) this.raf ||= requestAnimationFrame(this.frame);
  }

  /** 投影子的东西挪了、换了：影子也重算。只转镜头、换颜色用不着。 */
  private recast() {
    this.renderer.shadowMap.needsUpdate = true;
    this.wake();
  }
  private repaint = () => this.recast();

  /**
   * 显卡歇上两三秒就降到最省电那档，醒来要等它提速，独立显卡上量到一两下 100～500 毫秒的停顿，比走一格还久。
   * 这几下不算进动画，大家一起往后顺，棋子才不会直接跳到位。一秒以后、停了三次以后就不让了：本来就慢的机器照实演。
   * 停得更久的是切走了，照旧直接到位。返回这一帧该算多久。
   */
  private hold(gap: number, now: number) {
    if (!this.spare || gap <= 50 || gap > 1000 || now - gap - this.wokeAt > 1000) return gap;
    this.spare--;
    const late = gap - 17;
    for (const s of this.slides.values()) s.start += late;
    for (const o of this.burstLayer.children) o.userData.burst.start += late;
    for (const [id, at] of this.pingStart) this.pingStart.set(id, at + late);
    if (this.gliding) this.gliding.start += late;
    this.fx?.hold(late);
    return 17;
  }

  private frame = (now: number) => {
    this.raf = 0;
    const gap = this.hold(Math.max(0, now - this.lastFrame), now);
    this.lastFrame = now;
    this.stepGlide(now);
    this.animatePings(now);
    this.animateMoments(now);
    this.fx?.step(now, this.controls.getAzimuthalAngle());
    this.controls.update();
    this.fitHuds(gap);
    if (this.barsStale && performance.now() - this.cameraMovedAt > BAR_REST_MS) this.placeBars();
    this.renderer.render(this.scene, this.camera);
    if (this.gliding || this.barsStale || this.barsSliding || this.slides.size || this.burstLayer.children.length || this.pingLayer.children.length || this.fx?.busy) this.more = 1;
    if (this.more-- > 0) this.raf ||= requestAnimationFrame(this.frame);
  };

  private resize() {
    const { width, height } = this.box.getBoundingClientRect();
    if (width === 0 || height === 0) return;
    this.renderer.setSize(width, height, false);
    this.wake();
    this.camera.aspect = width / height;
    this.camera.updateProjectionMatrix();
    // 不随远近缩放的精灵：屏幕上的像素 = 缩放 × 投影矩阵 [1][1] × 画布高 / 2。
    badgeUnit = 2 / (this.camera.projectionMatrix.elements[5] * height);
    this.viewHeight = height;
    this.shade.value.set(height - 400, height - 240).multiplyScalar(this.renderer.getPixelRatio());
    this.barsStale = true;
    for (const layer of [this.pieceLayer, this.doorBadgeLayer, this.rotateLayer])
      layer.traverse((o) => {
        if (o.userData.px) sizeBadge(o as THREE.Sprite);
      });
    if (this.viewTouched) return;
    // 窗口变窄后候选可能一屏放不下了，先重算要不要看整张；镜头不用动的也看一眼候选有没有被裁掉。
    this.setSpread(this.span);
    if (this.before || !this.steady()) this.recenter();
    else if (this.revealing && !this.latest.current.glide) this.reveal(this.revealing.cells, this.revealing.topInset, this.revealing.covers, undefined, this.span);
  }

  /**
   * 棋子头顶的生命条和编号按镜头远近缩小：生命条不宽过棋子在屏幕上的宽度，相邻棋子的就不会叠在一起。
   * 拉近到一格比生命条宽时用原大小；拉得很远时最小缩到四成，数字看不清但条还认得出是谁的。
   * 和棋子同格的标记也在这里按镜头摆位置、定大小（cornerMark）。
   * 生命条换了位置的（placeBars），在这里滑过去；挂在底座前沿的跟着镜头转，始终在朝镜头的一侧。
   * 每帧算一次：几十枚棋子，只是几次矩阵乘法。ms 是离上一帧多久。
   */
  private fitHuds(ms: number) {
    const p5 = this.camera.projectionMatrix.elements[5];
    const at = new THREE.Vector3();
    // 一个世界单位（一格）在这个物体的深度上占多少屏幕像素。
    const cellPx = (o: THREE.Object3D) => (this.viewHeight * p5) / (2 * Math.max(0.1, -o.getWorldPosition(at).applyMatrix4(this.camera.matrixWorldInverse).z));
    const turn = this.controls.getAzimuthalAngle();
    const step = 1 - Math.exp(-ms / 70);
    this.front.position.setFromSphericalCoords(1, Math.PI / 2 - 0.2, turn - 0.45);
    this.rim.position.setFromSphericalCoords(1, Math.PI / 2 - 0.3, turn + Math.PI - 0.7);
    // 地上的字转到正对镜头的那一边，按直角转，不斜出格子。
    const side = Math.round(turn / (Math.PI / 2)) * (Math.PI / 2);
    const words = this.lifeWords();
    this.barsSliding = false;
    for (const layer of [this.markLayer, this.hintLayer])
      for (const o of layer.children) {
        if (!o.userData.note) continue;
        o.rotation.z = side;
        // 前面那枚头顶写着“12/12”，正好落在这格的步数上：步数先不写，免得连成一个数。
        const p = words.length && o.localToWorld(at.set(0.33, -0.29, 0)).project(this.camera);
        o.visible = !p || !words.some((w) => p.x > w.left && p.x < w.right && p.y > w.bottom && p.y < w.top);
      }
    // 路上的短牌伸出屏幕就往里挪，和 2D 一样；那一格自己都不在屏幕里的不管。
    const wide = this.viewHeight * this.camera.aspect;
    for (const o of this.walkLayer.children as THREE.Sprite[]) {
      if (!o.userData.px) continue;
      const [w] = o.userData.px as [number, number];
      const x = ((o.getWorldPosition(at).project(this.camera).x + 1) / 2) * wide;
      const edge = w / 2 + 6;
      o.center.x = 0.5 - (x < 0 || x > wide ? 0 : Math.min(Math.max(x, edge), wide - edge) - x) / w;
    }
    // 带生命条的小牌和棋子的生命条同一个倍数，远了一起变小，不会比旁边的棋子还大。
    const fitLife = (badge: THREE.Sprite | null | undefined, px: number) => {
      if (!badge?.userData.life) return;
      const zoom = plateZoom(badge, px);
      if (badge.userData.zoom === zoom) return;
      badge.userData.zoom = zoom;
      sizeBadge(badge);
    };
    for (const o of this.doorBadgeLayer.children) fitLife(o as THREE.Sprite, cellPx(o));
    for (const g of this.pieces.values()) {
      const mark = g.userData.mark as THREE.Group | undefined;
      fitLife((g.userData.badge ?? mark?.children[1]) as THREE.Sprite | undefined, cellPx(g) * g.scale.x);
      if (mark) {
        const [dx, dy] = g.userData.corner as [number, number];
        const { x, z, px } = cornerMark(dx, dy, turn, cellPx(g));
        // 抬到底座顶面的高度。
        mark.position.set(x, 0.07, z);
        const [face, badge] = mark.children as THREE.Sprite[];
        face.userData.px = [px, px];
        sizeBadge(face);
        // 剩余生命和标记枚数的小牌贴在图标下沿。
        if (badge) badge.center.y = 1 + px / 2 / ((badge.userData.px as [number, number])[1] * ((badge.userData.zoom as number | undefined) ?? 1));
      }
      const bodies = g.userData.bodies as THREE.Group | undefined;
      if (bodies) bodies.rotation.y = facing(...(g.userData.size as [number, number]), turn);
      const hud = g.userData.hud as Hud | undefined;
      if (!hud) continue;
      const { at: now, to } = hud.bar.userData.move as BarMove;
      // 差得看不出来就算滑到了。
      const near = [0, 1, 2].every((i) => Math.abs(to[i] - now[i]) < 0.004);
      for (const i of [0, 1, 2]) now[i] = near ? to[i] : now[i] + (to[i] - now[i]) * step;
      if (!near) this.barsSliding = true;
      hud.bar.center.set(now[0], now[1]);
      const [rx, ry, rz] = rimOf(g, turn);
      hud.bar.position.set(rx * now[2], (ry - hud.bar.parent!.position.y) * now[2], rz * now[2]);
      // 乘上棋子占的格数和所在组的缩放。
      const widthPx = cellPx(hud.tag) * (g.userData.size as [number, number])[0] * g.scale.x;
      const room = roomFor(widthPx);
      if (hud.bar.userData.plate?.no && hud.bar.userData.room !== room) {
        hud.bar.userData.room = room;
        setPlate(hud.bar, Boolean(hud.bar.userData.hot));
        this.barsStale = true;
      }
      const zoom = plateZoom(hud.bar, widthPx);
      if (hud.tag.userData.zoom === zoom) continue;
      hud.tag.userData.zoom = zoom;
      hud.bar.userData.zoom = zoom;
      if (hud.tag.userData.px) sizeBadge(hud.tag);
      if (hud.bar.userData.px) sizeBadge(hud.bar);
    }
  }

  /** 头顶写着点数的小牌盖住屏幕上哪几块（-1 到 1 的屏幕坐标），四周多算半个字。 */
  private lifeWords() {
    const out: { left: number; right: number; top: number; bottom: number }[] = [];
    const v = new THREE.Vector3();
    for (const g of this.pieces.values()) {
      const bar = (g.userData.hud as Hud | undefined)?.bar;
      // 旧皮肤的生命条一直写着数，新的只在指到、选中、打得到时写。
      if (!bar?.visible || (bar.userData.plate && !bar.userData.hot) || !bar.userData.px) continue;
      const zoom = (bar.userData.zoom as number | undefined) ?? 1;
      const [w, h] = (bar.userData.px as [number, number]).map((n) => (n * zoom * 2) / this.viewHeight);
      const slim = this.camera.aspect;
      bar.getWorldPosition(v).project(this.camera);
      const pad = 16 / this.viewHeight;
      const left = v.x - (bar.center.x * w + pad) / slim;
      const bottom = v.y - bar.center.y * h - pad;
      out.push({ left, right: left + (w + 2 * pad) / slim, bottom, top: bottom + h + 2 * pad });
    }
    return out;
  }

  /** 头顶小牌的上沿离地图顶多少像素：指着的名字写在它上面，不盖住刚写出来的点数。没有小牌是无穷大。 */
  private plateTop(id: string) {
    const bar = (this.pieces.get(id)?.userData.hud as Hud | undefined)?.bar;
    if (!bar?.visible || !bar.userData.plate) return Infinity;
    const at = bar.getWorldPosition(new THREE.Vector3()).project(this.camera);
    return ((1 - at.y) / 2) * this.viewHeight - (bar.userData.px as [number, number])[1] - 6;
  }

  /** 换了皮：指到、选中、打得到的，头顶的小牌写出还剩几点。 */
  private warm() {
    this.wake();
    if (!ink.skin) return;
    const { selectedId, inRange, marks } = this.latest.current;
    const aim = (marks ?? []).filter((m) => m.target);
    const heat = (s: THREE.Sprite | undefined, hot: boolean) => {
      if (s?.userData.plate && s.userData.hot !== hot) setPlate(s, hot);
    };
    for (const [id, g] of this.pieces) {
      const { kind } = g.userData.pick as Pick;
      const at = g.userData.at as THREE.Vector3;
      const [w, h] = (g.userData.size ?? [1, 1]) as [number, number];
      const aimed = aim.some((m) => (m.tokenId ? m.tokenId === id : !m.edges && Math.abs(m.x + 0.5 - at.x) < w / 2 && Math.abs(m.y + 0.5 - at.z) < h / 2));
      const badge = (g.userData.hud as Hud | undefined)?.bar ?? g.userData.badge ?? (g.userData.mark as THREE.Group | undefined)?.children[1];
      heat(badge as THREE.Sprite | undefined, aimed || id === selectedId || Boolean(inRange?.includes(id)) || this.pointed === `${kind}:${id}`);
    }
    for (const o of this.doorBadgeLayer.children) {
      const edges = o.userData.edges as string[];
      heat(o as THREE.Sprite, edges.some((e) => this.pointed === `door:${e}` || aim.some((m) => m.edges?.includes(e))));
    }
  }

  /**
   * 决定每条生命条摆哪：压住后面标记的图案就让开（RE-028，规则在 pickSpots）。
   * 只在镜头停稳、或盘面变了以后算一次，不是每帧算：几十条生命条和几十枚标记两两比一遍。
   * 位置按棋子的落点算，不等它滑完。
   */
  private placeBars() {
    this.barsStale = false;
    const { elements } = this.camera.projectionMatrix;
    const v = new THREE.Vector3();
    /** 棋子（或标记）自己坐标里的一点在屏幕上的位置，和一格在那个深度上占多少像素。 */
    const onScreen = (g: THREE.Object3D, x: number, y: number, z: number) => {
      v.set(x, y, z).multiplyScalar(g.scale.x).add(g.userData.at as THREE.Vector3).applyMatrix4(this.camera.matrixWorldInverse);
      const cell = (this.viewHeight * elements[5]) / (2 * Math.max(0.1, -v.z));
      return { x: v.x * cell, y: -v.y * cell, cell };
    };
    const turn = this.controls.getAzimuthalAngle();
    const lean = Math.cos(this.controls.getPolarAngle());
    const bars: { move: BarMove; tag: Box; spots: BarSpot[] }[] = [];
    const faces: Box[] = [];
    const others: Box[] = [];
    for (const g of this.pieces.values()) {
      const mark = g.userData.mark as THREE.Group | undefined;
      const hud = g.userData.hud as Hud | undefined;
      if (mark) {
        const [w, h] = mark.children[0].userData.px as [number, number];
        others.push({ ...onScreen(g, mark.position.x, mark.position.y, mark.position.z), w, h });
      } else if (hud) {
        const head = onScreen(g, 0, hud.tag.parent!.position.y, 0);
        const { px } = hud.tag.userData as { px: [number, number] };
        const zoom = ink.skin ? lifeZoom(head.cell * (g.userData.size as [number, number])[0] * g.scale.x) : (hud.tag.userData.zoom as number);
        const size = (hud.bar.userData.rest ?? [HP_W / 2, HP_H / 2]) as [number, number];
        const tag = { x: head.x, y: head.y - (px[1] * zoom) / 2, w: px[0] * zoom, h: px[1] * zoom };
        if (hud.bar.visible) bars.push({ move: hud.bar.userData.move as BarMove, tag, spots: barSpots(head, onScreen(g, ...rimOf(g, turn)), px, size, zoom, ink.skin ? 0 : HUD_GAP) });
        else others.push(tag);
      } else if ((g.userData.pick as Pick).kind === "token") {
        // 只护住图案正中三成：边上被压住一点照样认得出，不为它挪。
        const { x, y, cell } = onScreen(g, 0, 0.07, 0);
        const size = 0.66 * g.scale.x * cell * 0.3;
        faces.push({ x, y, w: size, h: size * lean });
        const badge = g.userData.badge as THREE.Sprite | null;
        if (badge) {
          const [w, h] = (badge.userData.px as [number, number]).map((n) => n * g.scale.x * ((badge.userData.zoom as number | undefined) ?? 1));
          const at = onScreen(g, 0, badge.position.y, 0);
          others.push({ x: at.x, y: at.y - h / 2, w, h });
        }
      }
    }
    const still = reducedMotion();
    pickSpots(bars, faces, others).forEach((n, i) => {
      const { move, spots } = bars[i];
      move.to = [spots[n].cx, spots[n].cy, spots[n].rim];
      if (still) move.at = [...move.to];
    });
    this.barsSliding = true;
  }

  /** 回到默认镜头；还有要露出来的格子就接着让开（顶栏的复位视角、窗口变化时的自动复位都走这里，和 2D 一样）。 */
  recenter() {
    this.resetView();
    if (this.before) return;
    if (this.revealing) this.reveal(this.revealing.cells, this.revealing.topInset, this.revealing.covers, undefined, this.span);
    else if (this.kept) this.expose(this.kept.cells, this.topInset, this.kept.covers);
  }

  /** 刚从平面图切过来：正盯着的那枚连同四周一圈要在画面里，和切回去时一样。有要点的格子要露、正推近看着打的，听它们的。 */
  keep(cells: { x: number; y: number }[], covers: () => Cover[]) {
    if (this.revealing || this.before) return;
    this.kept = { cells, covers };
    this.land();
    this.expose(cells, this.topInset, covers);
  }

  // ---- 地图 ----

  setMap(map: MapDef, key: string) {
    if (key === this.mapKey) return;
    const first = this.map?.id !== map.id;
    if (first) this.whole = false;
    // 剧情露出新板块时地图编号不变、取景范围变大，没动过镜头就重新摆一次。
    const grown = !first && JSON.stringify(mapBounds(this.map!)) !== JSON.stringify(mapBounds(map));
    this.mapKey = key;
    this.map = map;
    this.recast();
    clearGroup(this.doorLayer);
    for (const child of [...this.mapLayer.children]) if (child !== this.doorLayer) clearGroup(wrapOne(this.mapLayer, child));
    const art = Boolean(map.background || map.images?.length);
    if (art) {
      this.floorUntilLoaded(map);
      if (map.background) this.mapLayer.add(...this.tile({ ...map.background, rotation: 0 }));
      map.images?.forEach((img) => this.mapLayer.add(...this.tile(img)));
    } else {
      this.mapLayer.add(this.terrain(map), this.walls(map));
    }
    this.mapLayer.add(this.grid(map));
    this.doors(map);
    if (ink.skin) this.setDeck(map);

    if (first) {
      // 光照和阴影范围跟着地图走。
      const cx = map.width / 2;
      const cz = map.height / 2;
      const span = Math.max(map.width, map.height);
      this.sun.position.set(cx - span * 0.35, span * 0.9, cz + span * 0.25);
      this.sun.target.position.set(cx, 0, cz);
      const sc = this.sun.shadow.camera;
      sc.left = sc.bottom = -span * 0.75;
      sc.right = sc.top = span * 0.75;
      sc.far = span * 3;
      sc.updateProjectionMatrix();
      this.resetView();
    } else if (grown && !this.viewTouched) this.recenter();
  }

  /** 圆形投影台：深色台面、同心圈和刻度，外面一圈浅色机壳。只是衬底，不接点击。 */
  private setDeck(map: MapDef) {
    const b = mapBounds(map);
    const key = [b.x, b.y, b.w, b.h].join();
    if (key === this.deckKey) return;
    this.deckKey = key;
    clearGroup(this.deck);
    const R = Math.hypot(b.w, b.h) * 1.02;
    const S = 2048;
    const c = document.createElement("canvas");
    c.width = c.height = S;
    const g = c.getContext("2d")!;
    const m = S / 2;
    const arc = (r: number, from = 0, to = Math.PI * 2) => {
      g.beginPath();
      g.arc(m, m, m * r, from, to);
      g.stroke();
    };
    const spoke = (a: number, r0: number, r1: number) => {
      g.beginPath();
      g.moveTo(m + Math.cos(a) * m * r0, m + Math.sin(a) * m * r0);
      g.lineTo(m + Math.cos(a) * m * r1, m + Math.sin(a) * m * r1);
      g.stroke();
    };
    const glow = g.createRadialGradient(m, m, 0, m, m, m);
    glow.addColorStop(0, "#1c3a46");
    glow.addColorStop(0.6, "#0f1c21");
    glow.addColorStop(1, "#080d0f");
    g.fillStyle = glow;
    g.fillRect(0, 0, S, S);
    g.strokeStyle = "rgba(150,205,228,0.26)";
    g.lineWidth = 3;
    for (const r of [0.3, 0.5, 0.7, 0.86]) arc(r);
    g.strokeStyle = "rgba(150,205,228,0.1)";
    for (let i = 0; i < 12; i++) spoke((i / 12) * Math.PI * 2, 0.3, 0.86);
    g.strokeStyle = "rgba(243,166,59,0.75)";
    g.lineWidth = 6;
    for (const [from, to] of [[0.1, 0.62], [1.7, 2.1], [3.3, 3.9], [4.9, 5.1]]) arc(0.92, from, to);
    for (let i = 0; i < 180; i++) {
      const big = i % 15 === 0;
      g.strokeStyle = big ? "rgba(235,240,235,0.7)" : "rgba(150,205,228,0.35)";
      g.lineWidth = big ? 6 : 3;
      spoke((i / 180) * Math.PI * 2, 0.95, big ? 0.98 : 0.965);
    }
    const face = new THREE.Mesh(new THREE.CircleGeometry(R, 96), dimUnderHud(new THREE.MeshBasicMaterial({ map: canvasTexture(c) }), this.shade, "0.4"));
    face.rotation.x = -Math.PI / 2;
    face.position.y = -0.4;
    const rim = new THREE.Mesh(new THREE.TorusGeometry(R * 1.022, R * 0.02, 14, 160), dimUnderHud(new THREE.MeshStandardMaterial({ color: 0xa9a69b, roughness: 0.6 }), this.shade, "0.75"));
    rim.rotation.x = Math.PI / 2;
    rim.position.y = -0.42;
    this.deck.add(face, rim);
    this.deck.position.set(b.x + b.w / 2, 0, b.y + b.h / 2);
  }

  /** 顶栏的转动按钮：绕地图中心转 45°。开着阻尼，转角分几帧慢慢转完，连点会接着累加。 */
  turn(cw: boolean) {
    this.gliding = null;
    this.controls.rotateLeft(cw ? -Math.PI / 4 : Math.PI / 4);
    // 程序转动不发 start 事件，手动记下，免得窗口一变又自动复位。
    this.viewTouched = true;
  }

  /**
   * WASD 平移：镜头和看的点一起沿地面挪，方向按屏幕的上下左右投到地面上算，转过视角也是按 W 往屏幕上方走。
   * 速度和镜头离看的点的距离成正比：拉近时慢、拉远时快，屏幕上看着差不多快。
   */
  pan(x: number, y: number, dt: number) {
    this.gliding = null;
    this.viewTouched = true;
    const right = new THREE.Vector3(1, 0, 0).applyQuaternion(this.camera.quaternion).setY(0).normalize();
    const up = new THREE.Vector3(0, 1, 0).applyQuaternion(this.camera.quaternion).setY(0).normalize();
    const speed = this.camera.position.distanceTo(this.controls.target) * 0.6 * dt;
    const shift = right.multiplyScalar(x * speed).addScaledVector(up, -y * speed);
    this.camera.position.add(shift);
    this.controls.target.add(shift);
    this.controls.update();
  }

  /** 拖动、缩放、WASD 挪过了头就拉回来，留多少和平面图一样。自己摆的镜头（推近、跟着看、复位）不管。 */
  private keepNear() {
    if (!this.viewTouched || this.gliding || this.before || !this.map) return;
    const r = this.box.getBoundingClientRect();
    this.camera.updateMatrixWorld();
    const bottom = r.bottom - this.bottomInset;
    const mid = { clientX: r.left + r.width / 2, clientY: (r.top + this.hudSpace + bottom) / 2 };
    const at = this.groundAt(mid);
    if (!at) return;
    // 视角能转，画面的左右、上下不一定顺着格子：两头都按离正中近的那边算。投不到地面的一边不管。
    const half = Math.min(...[{ ...mid, clientX: r.right }, { ...mid, clientY: bottom }].map((p) => this.groundAt(p)).map((p) => (p ? Math.hypot(p[0] - at[0], p[1] - at[1]) : Infinity)));
    const [x, z] = strayed(at[0], at[1], landOf(this.map), [half, half]);
    if (!x && !z) return;
    const shift = new THREE.Vector3(x, 0, z);
    this.camera.position.add(shift);
    this.controls.target.add(shift);
  }

  /**
   * 状态条变高、待选区展开或收起、换人行动。没手动动过镜头时和 2D 一样重新摆：
   * 状态条本身变了就摆；待选区盖住地图北边才摆，收起时不马上放大回去，等换了人行动、能放大一成以上或有一截挪出了画面再放。
   */
  setHud(space: number, inset: number, turnKey: string, settled: boolean, homeKey: string, bottom: number, side: number) {
    if (this.before) return;
    const base = space !== this.hudSpace || bottom !== this.bottomInset || side !== this.sideInset;
    [this.bottomInset, this.sideInset] = [bottom, side];
    // 跟着对方看完、该自己动了：挪开的镜头放回来。
    const back = settled && !this.settled;
    this.settled = settled;
    // 只取了一块时，正在行动的棋子走出画面就跟过去。
    const walked = homeKey !== this.homeKey;
    this.homeKey = homeKey;
    if (walked || turnKey !== this.turnKey) this.kept = null;
    if (turnKey !== this.turnKey) this.regrow = true;
    [this.hudSpace, this.topInset, this.turnKey] = [space, inset, turnKey];
    // 这里比 reveal 先跑：上一批（对方刚动过的地方）已经不用看了就先放下，不然镜头刚摆回来又被它拉走。新的一批随后由 reveal 接上。
    const wanted = this.latest.current.focus ?? [];
    if (this.revealing && (wanted.length !== this.revealing.cells.length || wanted.some((c, i) => c.x !== this.revealing!.cells[i].x || c.y !== this.revealing!.cells[i].y))) this.revealing = null;
    if (this.viewTouched || !this.map) return;
    // 还在跟着看时不动，免得和播报抢镜头；手机上刚把镜头带到点中的那一项也一样。
    if (this.latest.current.glide || this.latest.current.bring) return;
    const { b, top, close } = this.shot();
    const slack = close && this.slack(top);
    // 刚打开时先按没量到的高度摆了一次：量到了要重摆，不然往后给头顶让位还按那个高度算。
    if (!slack && !(ink.skin && base) && this.steady()) return;
    const grow = this.regrow && (close || this.cut(top) || this.placed.distance > this.place(b, top).distance * 1.1);
    if (grow) this.regrow = false;
    if (ink.skin && back) return this.glide(() => this.recenter());
    // 只取一块时换个地方看是滑过去的，和 2D 一样。
    if (close && this.framed.close && (back || grow || walked || slack)) return this.glide(() => this.recenter());
    if (base || back || grow || close !== this.framed.close || (top > this.fitted && Math.min(this.screenY(0, this.framed.b.y), this.headTop()) < inset + 6)) return this.recenter();
    // 跟着看的时候有棋子走上顶排，看完再让。
    this.makeRoom();
  }

  /** 默认镜头下离地 y 高、第 z 行的一点在屏幕上离地图区顶多少像素；左右不影响高低。 */
  private screenY(y: number, z: number) {
    const { b } = this.framed;
    this.camera.updateMatrixWorld();
    return ((1 - new THREE.Vector3(b.x + b.w / 2, y, z).project(this.camera).y) / 2) * this.viewHeight;
  }

  /** 框住的那一块里，棋子头顶的字最高到哪（离地图区顶多少像素）。 */
  private headTop() {
    const { b } = this.framed;
    const cell = this.cellPx();
    return Math.min(...this.heads(b).map((h) => this.screenY(h.y, b.y + b.h / 2 + h.z) - h.label(cell)));
  }

  /** 画面中间一格多少像素。 */
  private cellPx() {
    return this.viewHeight / (2 * this.tan * this.camera.position.distanceTo(this.controls.target));
  }

  /** 站在这一块里的棋子的头顶，给 frameMap 让位用。按落点算，不等它滑完；倒下的、模型和字都没有的不用让。 */
  private heads(b: { x: number; y: number; w: number; h: number }): Head[] {
    return [...this.pieces.values()].flatMap((g) => {
      const at = g.userData.at as THREE.Vector3;
      if (!g.userData.hud || at.x < b.x || at.x > b.x + b.w || at.z < b.y || at.z > b.y + b.h) return [];
      const scale = g.scale.x;
      const wide = (g.userData.size as [number, number])[0] * scale;
      return [{ z: at.z - (b.y + b.h / 2), y: at.y + (g.userData.head as number) * scale, label: (cell: number) => (ink.skin ? Math.max(PLATE_HOT, PLATE_H * lifeZoom(cell * wide)) : LABEL_H * lifeZoom(cell * wide)) }];
    });
  }

  /** 顶上留出 top 像素时，框住这一块的镜头摆在哪。 */
  private place(b: { x: number; y: number; w: number; h: number }, top: number) {
    return frameMap(b.w, b.h, this.tan, this.aspect, top, this.viewHeight, this.heads(b), this.bottomInset);
  }

  /**
   * 默认镜头下有棋子站上顶排、头伸到状态条底下了：重新摆一次，把它让出来。只管让，不管收：
   * 它走开以后等换了人行动、能放大一成以上再放回去（setHud），免得一步一缩放。
   */
  private makeRoom(now = false) {
    if (this.viewTouched || !this.map || this.viewHeight <= 1 || this.latest.current.glide || this.latest.current.bring) return;
    const { b } = this.framed;
    if (clears(this.placed, b.h, this.tan, this.fitted, this.viewHeight, this.heads(b))) return;
    // 再高也只让到 frameMap 肯让的地方，已经摆在那儿了就不动。
    const { distance, raise } = this.place(b, this.fitted);
    if (Math.abs(distance - this.placed.distance) < 0.01 && Math.abs(raise - this.placed.raise) < 0.01) return;
    if (now) this.recenter();
    else this.glide(() => this.recenter());
  }

  /** 状态条收短了，地图上面空出一格多、下面却出了画面：挪上去就能多露几格。 */
  private slack(top: number) {
    const all = mapBounds(this.map!);
    this.camera.updateMatrixWorld();
    const [north, south] = [all.y, all.y + all.h].map((z) => ((1 - new THREE.Vector3(all.x + all.w / 2, 0, z).project(this.camera).y) / 2) * this.viewHeight);
    return north - top > READ_CELL && south > this.floor + 10;
  }

  /** 让位时挪过镜头，框住的那一块有一截出了画面或压在状态条下面。 */
  private cut(top: number) {
    const { b } = this.framed;
    this.camera.updateMatrixWorld();
    return [b.x, b.x + b.w].some((x) =>
      [b.y, b.y + b.h].some((z) => {
        const v = new THREE.Vector3(x, 0, z).project(this.camera);
        const y = ((1 - v.y) / 2) * this.viewHeight;
        return Math.abs(v.x) > 1.02 || y < top - 10 || y > this.floor + 10;
      }),
    );
  }

  private get tan() {
    return Math.tan(THREE.MathUtils.degToRad(this.camera.fov / 2));
  }

  /** 整图取景能用的宽高比：两边让给小窗的不算。 */
  private get aspect() {
    return this.camera.aspect * (1 - (2 * this.sideInset) / (this.viewHeight * this.camera.aspect));
  }

  /** 图的南边最低能到哪：底座上沿。 */
  private get floor() {
    return this.viewHeight - this.bottomInset;
  }

  /** 状态条本身占掉的像素。 */
  private get baseTop() {
    return this.hudSpace ? Math.min(this.hudSpace + 6, this.viewHeight / 2) : 0;
  }

  /** 状态条连同展开的待选区一共占掉的像素。 */
  private get panelTop() {
    return this.topInset + 6;
  }

  /** 镜头离多远时一格在屏幕上宽 px 像素。 */
  private farFor(px: number) {
    return this.viewHeight / (2 * this.tan * px);
  }

  /**
   * 放整张时一格不到 tiny 像素，就改成一格 read 像素、只取一块。
   * 指挥舱在手机上是竖着一长条，横着放下整张只占中间一截：按高度放满，左右出屏的拖着看。
   */
  private get cells() {
    if (!ink.skin || this.viewHeight * this.camera.aspect > NARROW) return { tiny: TINY_CELL, read: READ_CELL };
    const { distance } = frameMap(0, mapBounds(this.map!).h, this.tan, this.aspect, this.baseTop, this.viewHeight, [], this.bottomInset);
    const read = Math.min(PHONE_CELL, Math.max(READ_CELL, this.viewHeight / (2 * this.tan * distance)));
    return { tiny: read * 0.9, read };
  }

  /** 默认镜头框住哪一块、顶上留多少像素：平常是整张图、只让出状态条，待选区开着时连它一起让；整张放进来看不清棋子的大图只取一块（frameMap 的 closeUp）。 */
  private shot() {
    const all = mapBounds(this.map!);
    // 裁不裁只看状态条最高时占的，状态条一高一矮、待选区一开一合时不在整张和一块之间来回跳。
    const tiny = this.fitDistance(this.baseTop) > this.farFor(this.cells.tiny);
    const close = tiny && !this.whole && !this.spread;
    const top = spreadTop(this.panelTop, this.floor, this.spread) ?? shortTop(this.baseTop, this.panelTop, this.spread, close) ?? fitTop(this.baseTop, this.panelTop, (t) => 1 / this.fitDistance(t));
    const room = roomAt(this.farFor(this.cells.read), this.tan, this.aspect, top, this.viewHeight, this.bottomInset);
    const { home = [], homeRing = 0 } = this.latest.current;
    const pieces = around(home, homeRing, all, room.w, room.h);
    return { b: close ? closeUp(all, room.w, room.h, pieces) : all, pieces, top, tiny, close };
  }

  /** 只取了一块、要看的棋子也都还露着：不用重新摆。 */
  private steady() {
    if (!this.map || !this.framed.close) return false;
    const { b, pieces, top, close } = this.shot();
    if (!close) return false;
    // 跟着对方看时没有要看的棋子，交给跟随；场上没有自己的棋子时照样重摆，不能当成都露着。
    if (!this.latest.current.home) return true;
    const mine = pieces.filter((c) => within(b, c));
    this.camera.updateMatrixWorld();
    return mine.length > 0 && this.headTop() >= top - 1 && mine.every((c) =>
      [0, 1].every((d) => {
        const v = new THREE.Vector3(c.x + d, 0, c.y + d).project(this.camera);
        const y = ((1 - v.y) / 2) * this.viewHeight;
        return Math.abs(v.x) <= 1 && y >= top && y <= this.floor;
      }),
    );
  }

  /** 要露出来的格子散不散：变了就在整张和一块之间换。 */
  private setSpread(cells: { x: number; y: number }[]) {
    if (!this.map || this.viewHeight <= 1) return;
    // 放不放得下按待选区下面真正剩的地方算，和 2D 一样。
    const room = roomAt(this.farFor(this.cells.read), this.tan, this.aspect, this.panelTop, this.viewHeight, this.bottomInset);
    const wide = spreads(cells, room.w, room.h);
    // 已经是整张、待选区或状态条的高矮又变了的，也重摆一次。
    const top = spreadTop(this.panelTop, this.floor, wide);
    if (wide === this.spread && !(top !== undefined && Math.abs(top - this.fitted) > 1)) return;
    this.spread = wide;
    if (!this.viewTouched) this.resetView();
  }

  /** 顶栏的复位按钮：先看整张图；已经是整张图了，大图就回到棋子跟前。 */
  home() {
    this.whole = this.viewTouched || !this.whole;
    this.kept = null;
    this.recenter();
  }

  /** 顶上留出 top 像素时，镜头离地图中心多远整张图刚好放下；留不下时是无穷远。 */
  private fitDistance(top: number) {
    // 和 2D 一样按有板块的格子取景。
    const b = mapBounds(this.map!);
    return frameMap(b.w, b.h, this.tan, this.aspect, top, this.viewHeight, [], this.bottomInset).distance;
  }

  /** 镜头从南边斜 50° 看过去，整张图（大图是其中一块）刚好放在状态条下面。 */
  resetView() {
    this.gliding = null;
    this.before = null;
    const map = this.map;
    // 还没量到地图区多大时不摆，量到了 resize 会来摆。
    if (!map || this.viewHeight <= 1) return;
    this.wake();
    const { b, top, tiny, close } = this.shot();
    this.framed = { b, tiny, close };
    this.fitted = top;
    const { distance, raise } = (this.placed = this.place(b, top));
    // 屏幕向上在世界里是 (0, sin, -cos)。
    const up = new THREE.Vector3(0, Math.sin(TILT), -Math.cos(TILT)).multiplyScalar(raise);
    const cx = b.x + b.w / 2;
    const cz = b.y + b.h / 2;
    this.controls.target.set(cx, 0, cz).add(up);
    this.camera.position.set(cx, Math.cos(TILT) * distance, cz + Math.sin(TILT) * distance).add(up);
    this.viewTouched = false;
    this.controls.update();
    // 打到一半窗口变了大小、刷新后回来还在打：打完退回这里，眼下照旧推近。
    if (!this.duel) return;
    this.before = [this.camera.position.clone(), this.controls.target.clone()];
    this.closeIn(this.duel);
  }

  /** 一块板块贴图：本体加一层压暗的错位副本当板块厚度和投影。 */
  private tile(img: MapImage): THREE.Object3D[] {
    const quarter = img.rotation === 90 || img.rotation === 270;
    const iw = quarter ? img.h : img.w;
    const ih = quarter ? img.w : img.h;
    const tex = texture(assetUrl(img.assetId));
    const geo = new THREE.PlaneGeometry(iw, ih);
    geo.rotateX(-Math.PI / 2);
    const place = (m: THREE.Mesh, dx: number, y: number, dz: number) => {
      m.position.set(img.x + img.w / 2 + dx, y, img.y + img.h / 2 + dz);
      // SVG 里顺时针转 θ，俯视 XZ 平面时等于绕 Y 轴转 -θ。
      m.rotation.y = -((img.rotation ?? 0) * Math.PI) / 180;
      return m;
    };
    const body = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ map: tex, alphaTest: 0.5, roughness: 0.92, metalness: 0, transparent: (img.opacity ?? 1) < 1, opacity: img.opacity ?? 1 }));
    body.receiveShadow = true;
    const edge = new THREE.Mesh(geo, new THREE.MeshBasicMaterial({ map: tex, alphaTest: 0.5, color: 0x000000, transparent: true, opacity: 0.55, depthWrite: false }));
    return [place(edge, 0.05, 0.002, 0.09), place(body, 0, FLOOR, 0)];
  }

  /**
   * 板块图没下载完时先铺一层底色地板，配上格线能看清地图的样子。它比贴图低一点，图到一张盖一张，全到了再撤，换的时候不闪。
   * 都下载过的（切回 2D 再进来）不铺。
   */
  private floorUntilLoaded(map: MapDef) {
    const waiting = [...(map.background ? [map.background] : []), ...(map.images ?? [])].map((i) => texture(assetUrl(i.assetId))).filter((t) => !t.image);
    if (!waiting.length) return;
    const pts: number[] = [];
    for (let y = 0; y < map.height; y++)
      for (let x = 0; x < map.width; x++) {
        if (isVoid(map, x, y)) continue;
        for (const [dx, dy] of [[0, 0], [0, 1], [1, 0], [1, 0], [0, 1], [1, 1]]) pts.push(x + dx, FLOOR - 0.01, y + dy);
      }
    const geo = new THREE.BufferGeometry();
    geo.setAttribute("position", new THREE.Float32BufferAttribute(pts, 3));
    geo.computeVertexNormals();
    const floor = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ color: 0x3a4350, roughness: 0.9 }));
    floor.receiveShadow = true;
    this.mapLayer.add(floor);
    let left = waiting.length;
    for (const t of waiting) whenLoaded(t, () => --left || (floor.visible = false));
  }

  /** 没有板块贴图的地图（演示包）按地形字符立体化：普通地板、困难地面略高一线（再高就盖住画在地上的可走格和描边）、阻挡格立成箱块、不可通行下沉。 */
  private terrain(map: MapDef) {
    const g = new THREE.Group();
    const mats = {
      ".": new THREE.MeshStandardMaterial({ color: 0x3a4350, roughness: 0.9 }),
      "~": new THREE.MeshStandardMaterial({ color: 0x5a5236, roughness: 1 }),
      "#": new THREE.MeshStandardMaterial({ color: 0x6b5a3e, roughness: 0.75 }),
      x: new THREE.MeshStandardMaterial({ color: 0x0f1114, roughness: 1 }),
    };
    const shape: Record<string, [number, number]> = { ".": [0.06, 0], "~": [0.1, -0.012], "#": [0.5, 0.22], x: [0.02, -0.03] };
    map.terrain.forEach((row, y) =>
      [...row].forEach((ch, x) => {
        if (ch === "_") return;
        const key = (ch in shape ? ch : ".") as keyof typeof mats;
        const [h, lift] = shape[key];
        const m = new THREE.Mesh(new THREE.BoxGeometry(key === "#" ? 0.86 : 0.98, h, key === "#" ? 0.86 : 0.98), mats[key]);
        m.position.set(x + 0.5, lift, y + 0.5);
        m.receiveShadow = true;
        m.castShadow = key === "#";
        g.add(m);
      }),
    );
    return g;
  }

  /** 演示地图的墙和矮障碍立起来；有板块图的地图墙画在图上，不另立。 */
  private walls(map: MapDef) {
    const g = new THREE.Group();
    const wall = new THREE.MeshStandardMaterial({ color: 0x59636f, roughness: 0.5, metalness: 0.4 });
    for (const e of map.edges) {
      if (e.kind === "door") continue;
      const s = edgeSegment(e.id);
      if (!s) continue;
      const [x1, y1, x2, y2] = s;
      // 不可通行边不挡视线，不立起来，贴地画一串虚线（#329）。
      if (e.kind === "impassable") {
        dashes(g, x1, y1, x2, y2, 0.08, 0.18, 0.1, 0.05, false, 0xe8b14a);
        continue;
      }
      const horizontal = y1 === y2;
      const h = e.kind === "wall" ? 0.6 : 0.3;
      const m = new THREE.Mesh(new THREE.BoxGeometry(horizontal ? 1.04 : 0.1, h, horizontal ? 0.1 : 1.04), wall);
      m.position.set((x1 + x2) / 2, h / 2, (y1 + y2) / 2);
      m.castShadow = true;
      g.add(m);
    }
    return g;
  }

  private grid(map: MapDef) {
    const pts: number[] = [];
    const seen = new Set<string>();
    const seg = (x1: number, z1: number, x2: number, z2: number) => {
      const k = `${x1},${z1},${x2},${z2}`;
      if (seen.has(k)) return;
      seen.add(k);
      pts.push(x1, 0.04, z1, x2, 0.04, z2);
    };
    for (let y = 0; y < map.height; y++)
      for (let x = 0; x < map.width; x++) {
        if (isVoid(map, x, y)) continue;
        seg(x, y, x + 1, y);
        seg(x, y + 1, x + 1, y + 1);
        seg(x, y, x, y + 1);
        seg(x + 1, y, x + 1, y + 1);
      }
    const geo = new THREE.BufferGeometry();
    geo.setAttribute("position", new THREE.Float32BufferAttribute(pts, 3));
    return new THREE.LineSegments(geo, new THREE.LineBasicMaterial({ color: 0xffffff, transparent: true, opacity: 0.13, depthWrite: false }));
  }

  /** 关着的门立成一道门板；开着的门板降到地面只露一条边，还能点它关上。 */
  private doors(map: MapDef) {
    for (const e of map.edges) {
      if (e.kind !== "door") continue;
      const s = edgeSegment(e.id);
      if (!s) continue;
      const [x1, y1, x2, y2] = s;
      const horizontal = y1 === y2;
      // 和 2D 一样用铜色：关着是一块立起来的门板，开着只在地上留一条细条。
      const h = e.open ? 0.03 : 0.5;
      const t = e.open ? 0.06 : 0.12;
      const m = new THREE.Mesh(
        new THREE.BoxGeometry(horizontal ? 0.94 : t, h, horizontal ? t : 0.94),
        new THREE.MeshStandardMaterial({ color: e.open ? 0x7a5426 : 0xb8722a, roughness: 0.45, metalness: 0.35 }),
      );
      m.position.set((x1 + x2) / 2, FLOOR + h / 2, (y1 + y2) / 2);
      m.castShadow = !e.open;
      m.userData.door = e.id;
      this.doorLayer.add(m);
      // 点击范围不跟门板走：开着的门只剩地上一条细条，单靠它很难点中。
      const hit = new THREE.Mesh(new THREE.BoxGeometry(horizontal ? 0.94 : 0.3, 0.5, horizontal ? 0.3 : 0.94), new THREE.MeshBasicMaterial({ visible: false }));
      hit.position.set((x1 + x2) / 2, FLOOR + 0.25, (y1 + y2) / 2);
      hit.userData.pick = { kind: "door", id: e.id } satisfies Pick;
      this.doorLayer.add(hit);
    }
  }

  /** 有板块图时的地形标注（顶栏的地形开关）：困难、阻挡、不可通行半透明色块，墙和障碍画成细线。 */
  /** 关着的门上方挂锁和剩余生命，和 2D 一样；开着的门不标。 */
  setDoorBadges(doors: DoorObject[]) {
    clearGroup(this.doorBadgeLayer);
    for (const d of doors) {
      if (d.open || (!d.shut && d.health === null)) continue;
      const s = objectBadge(d.shut, d.health === null ? null : Math.max(0, d.health - d.damage), d.health ?? 0);
      s.position.set(d.cx, FLOOR + 0.62, d.cy);
      s.userData.edges = d.edgeIds;
      this.doorBadgeLayer.add(s);
    }
    this.warm();
  }

  setOverlay(map: MapDef, on: boolean) {
    clearGroup(this.overlayLayer);
    const art = Boolean(map.background || map.images?.length);
    if (!art || !on) return;
    const color: Record<string, [number, number]> = { "#": [0xe0574f, 0.28], x: [0x000000, 0.45] };
    map.terrain.forEach((row, y) =>
      [...row].forEach((ch, x) => {
        const c = color[ch];
        if (ch === "~") this.overlayLayer.add(hatched(x, y));
        else if (c) this.overlayLayer.add(flatSquare(x, y, 1, 1, c[0], c[1], 0.042));
      }),
    );
    for (const e of map.edges) {
      if (e.kind === "door") continue;
      const s = edgeSegment(e.id);
      if (!s) continue;
      const [x1, y1, x2, y2] = s;
      // 不可通行边用和阻挡边同样粗细、同样颜色的管子，只是断开成虚线：贴图上的细虚线在亮处会看不清。
      if (e.kind === "impassable") dashedTube(this.overlayLayer, x1, y1, x2, y2, 0.06, 0.025, 0xe8b14a);
      else this.overlayLayer.add(tube(new THREE.Vector3(x1, 0.06, y1), new THREE.Vector3(x2, 0.06, y2), 0.025, e.kind === "wall" ? 0xe0574f : 0xe8b14a));
    }
  }

  // ---- 棋子和标记物 ----

  setPieces(p: MapViewProps) {
    const first = !this.pieces.size;
    const alive = new Set<string>();
    const colors = seatColors(this.box);
    // 同格叠放的棋子和 2D 一样缩小散开；选中环跟着用（setMarks）。
    this.stack = stackLayout(p.figures);
    /** 每组几枚，倒下的也算：只剩一枚了编号还是它的。 */
    const sizes = new Map<string, number>();
    for (const f of p.figures) sizes.set(f.groupId, (sizes.get(f.groupId) ?? 0) + 1);
    for (const f of p.figures) {
      if (f.x === null || f.y === null) continue;
      const unit = p.units.get(f.unitDefId);
      const active = p.groupsActivated.has(f.groupId);
      // 外观相关的字段变了才重建，只是挪位置就直接改坐标；生命、状态、编号只换头顶的材质（下面 hud），不重建模型。
      const key = [f.w, f.h, f.owner, colors[f.owner], f.defeated, active, f.unitDefId, unit?.model ?? "", unit?.image ?? ""].join("|");
      alive.add(f.id);
      let g = this.pieces.get(f.id);
      if (!g || this.pieceKeys.get(f.id) !== key) {
        // 重建的（比如激活后底座变暗）接着用原来的位置，生命条不从头顶重新滑一遍。
        const move = (g?.userData.hud as Hud | undefined)?.bar.userData.move;
        if (g) clearGroup(wrapOne(this.pieceLayer, g));
        g = this.figure(f, unit, active, colors[f.owner]);
        if (move && g.userData.hud) (g.userData.hud as Hud).bar.userData.move = move;
        this.pieces.set(f.id, g);
        this.pieceKeys.set(f.id, key);
        this.pieceLayer.add(g);
      }
      const st = this.stack.get(f.id);
      const at = new THREE.Vector3(f.x + f.w / 2 + (st?.dx ?? 0), FLOOR, f.y + f.h / 2 + (st?.dy ?? 0));
      g.userData.at = at;
      if (this.down?.pick?.id !== f.id) g.position.copy(at);
      g.scale.setScalar(st?.s ?? 1);
      g.userData.size = [f.w, f.h];
      this.bodies?.wear(g, f.defeated ? [] : bodiesOf(f, p.conditions), f.w, f.h);
      const hud = g.userData.hud as Hud | undefined;
      if (hud) {
        const inv = 1 / (st?.s ?? 1);
        const conds = f.conditions.map((c) => p.conditions.get(c)?.color ?? "#999999");
        const max = maxHealth(f, unit);
        if (ink.skin) {
          const no = (sizes.get(f.groupId) ?? 1) > 1 ? figureNo(f) : "";
          hud.bar.userData.plate = { hp: Math.max(0, max - f.damage), max, no, seat: colors[f.owner], conds, wounded: f.flags.wounded, markers: markerTotal(f.markers) } satisfies Plate;
          hud.bar.userData.inv = inv;
          setPlate(hud.bar, Boolean(hud.bar.userData.hot));
          continue;
        }
        setHud(hud.tag, tagMaterial(figureNo(f), colors[f.owner], conds, markerTotal(f.markers), f.flags.wounded), inv);
        hud.bar.visible = max > 0;
        if (max > 0) setHud(hud.bar, hpBarMaterial(Math.max(0, max - f.damage), max), inv);
      }
    }
    // 和棋子同格的标记物摆在格角、画在棋子上面，和 2D 一样（tokenLayout）；角上的位置跟着镜头转，由 fitHuds 每帧摆。
    const places = tokenLayout(p.tokens, p.figures);
    for (const t of p.tokens) {
      const def = t.defId ? p.tokenDefs.get(t.defId) : undefined;
      const st = places.get(t.id);
      // 外圈：轮到移动的用强调色（和 setMarks 里平放的那圈同色），被带着的用携带者的座位色。
      const ring = !st?.top ? null : t.id === p.movingTokenId ? "#d8b169" : st.held ? colors[st.held as Owner] : null;
      const key = [t.faceUp, t.color, t.backImage ?? "", t.backColor ?? "", t.label, t.defId, def?.model ?? "", def?.image ?? "", t.health ?? "", t.damage ?? 0, markerTotal(t.markers), st?.s ?? 1, st?.top ?? "", ring ?? ""].join("|");
      alive.add(t.id);
      let g = this.pieces.get(t.id);
      if (!g || this.pieceKeys.get(t.id) !== key) {
        if (g) clearGroup(wrapOne(this.pieceLayer, g));
        g = st?.top ? this.cornerToken(t, def, ring) : this.token(t, def, st?.s ?? 1);
        this.pieces.set(t.id, g);
        this.pieceKeys.set(t.id, key);
        this.pieceLayer.add(g);
      }
      // 同格的标记组摆在格子正中，格角的偏移留给 fitHuds；大小按屏幕像素定，组不缩。
      g.userData.corner = [st?.dx ?? 0, st?.dy ?? 0];
      const [dx, dy] = st && !st.top ? [st.dx, st.dy] : [0, 0];
      const at = new THREE.Vector3(t.x + 0.5 + dx, FLOOR, t.y + 0.5 + dy);
      g.userData.at = at;
      if (this.down?.pick?.id !== t.id) g.position.copy(at);
      g.scale.setScalar(st && !st.top ? st.s : 1);
    }
    for (const [id, g] of this.pieces)
      if (!alive.has(id)) {
        clearGroup(wrapOne(this.pieceLayer, g));
        this.pieces.delete(id);
        this.pieceKeys.delete(id);
      }
    this.barsStale = true;
    this.recast();
    this.warm();
    this.updateZones();
    this.makeRoom(first);
  }

  private figure(f: Figure, unit: UnitDef | undefined, activated: boolean, seatColor: string) {
    const g = new THREE.Group();
    g.userData.pick = { kind: "figure", id: f.id } satisfies Pick;
    const seat = new THREE.Color(seatColor);
    // 已激活的组底座变暗，一眼看出这回合谁动过了。
    if (activated) seat.lerp(new THREE.Color(0x3a3f47), 0.65);
    // 底座：本方颜色的圆台，大单位压成椭圆；没模型时顶面贴单位图（没图贴首字）。
    const glyph = (label: string) => glyphFace("#232a33", label, "#c9d1db", f.w, f.h);
    const face = (u: UnitDef | undefined) => {
      if (u?.image) setFace(top, assetUrl(u.image), () => glyph(zhName(u)), (t) => coverFace(t, f.w, f.h));
      else top.map = glyph(u ? zhName(u) : "?");
    };
    const rim = new THREE.MeshStandardMaterial({ color: seat, roughness: 0.4, metalness: 0.25 });
    const top = new THREE.MeshStandardMaterial({ color: unit?.model ? 0x1b2028 : 0xffffff, roughness: 0.8 });
    if (!unit?.model) face(unit);
    // 单格棋子：p1（战役的指挥官方）底座是八角形、p2 是圆形，和 2D 一样只看形状也分得出两边。
    // 八条边从 π/8 起分，转完 90° 平边仍然朝东西南北；略放大一点，看上去和圆形一样大。
    const octagon = f.w === 1 && f.h === 1 && f.owner === "p1";
    const [k, sides, start] = octagon ? [1.06, 8, Math.PI / 8] : [1, 48, 0];
    const base = new THREE.Mesh(new THREE.CylinderGeometry(k, 1.03 * k, 0.06, sides, 1, false, start), [rim, top, rim]);
    // 圆柱顶面贴图默认朝右，转 90° 让图朝北（和 2D 一致）。缩放先于旋转生效，
    // 所以本地 z 轴才是转完后的东西方向：宽放 z、高放 x。
    base.scale.set(f.h * 0.46, 1, f.w * 0.46);
    base.rotation.y = Math.PI / 2;
    base.position.y = 0.03;
    base.castShadow = true;
    g.add(base);
    const ring = new THREE.Mesh(new THREE.RingGeometry(0.88 * k, k, sides, 1, start), new THREE.MeshBasicMaterial({ color: seat }));
    ring.rotation.x = -Math.PI / 2;
    ring.scale.set(f.w * 0.46, f.h * 0.46, 1);
    ring.position.y = 0.062;
    g.add(ring);
    const body = new THREE.Group();
    body.position.y = 0.06;
    g.add(body);
    const hit = hitBox(g, f.w * 0.48, f.h * 0.48, 0.3);
    // 头顶的编号和生命条（被击败的不显示）：先挂在底座上方，模型加载完再抬到模型头顶；内容由 setPieces 填。
    const hud = new THREE.Group();
    hud.position.y = 0.26;
    if (!f.defeated) {
      const tagSprite = hudSprite();
      tagSprite.center.set(0.5, 0);
      const bar = hudSprite();
      const up = ink.skin ? PLATE_UP : BAR_UP;
      bar.userData.move = { at: [...up], to: up } satisfies BarMove;
      if (ink.skin) {
        tagSprite.visible = false;
        tagSprite.userData.px = [0, 0];
      }
      hud.add(tagSprite, bar);
      g.add(hud);
      g.userData.hud = { tag: tagSprite, bar };
    }
    /** height 是模型在底座上露出的高度；点击柱子和头顶小牌跟着它。 */
    const tag = (height: number) => {
      hit.scale.y = Math.max(0.3, height + 0.06);
      hit.position.y = hit.scale.y / 2;
      g.userData.head = hud.position.y = Math.max(0.26, height + (ink.skin ? 0.06 : 0.18));
      this.barsStale = true;
    };
    if (unit?.model) {
      g.userData.head = HEAD_GUESS;
      void loadModel(unit.model).then((proto) => {
        // 到得晚，棋子已经换掉或者桌子已经收了。
        if (!g.parent) return;
        this.recast();
        if (proto) {
          const m = cloneModel(proto, this.paints);
          placeModel(m, f.w, f.h);
          body.add(m);
          tag((m.userData.size as THREE.Vector3).y * m.scale.y + m.position.y);
          // 比估的高，头又伸到状态条底下了。
          return this.makeRoom(true);
        } else {
          face(unit);
          top.color.set(0xffffff);
          top.needsUpdate = true;
        }
        tag(0.1);
      });
    } else tag(0.1);
    // 被击败的放倒在格子里，一眼能看出来又不挡路。
    if (f.defeated) {
      body.rotation.z = Math.PI / 2;
      body.position.set(0.25, 0.2, 0);
      base.visible = false;
      ring.visible = false;
    }
    return g;
  }

  /** 标记的顶面。底色和 2D 一样取 tokenLook；背面配了图就贴背面图，默认背面写名字的头一个字，不贴正面图和模型（3D 贴图不好去色）。 */
  private tokenFace(t: Token, def: TokenDef | undefined) {
    const { color, known } = tokenLook(t, def, "#aaaaaa");
    const label = def && t.label === def.name ? zhName(def) : t.label;
    const icon = known && t.faceUp ? tokenIconKind(def) : null;
    return {
      color,
      image: t.faceUp ? def?.image : t.backImage,
      plain: () => (icon ? iconFace(color, TOKEN_ICONS[icon]) : glyphFace(color, known ? label : "?")),
    };
  }

  private tokenBadge(t: Token, scale = 1) {
    const markers = markerTotal(t.markers);
    return t.health != null || markers ? objectBadge(false, t.health != null ? Math.max(0, t.health - (t.damage ?? 0)) : null, t.health ?? 0, scale, markers) : null;
  }

  /** 和棋子同格的标记：角上的小图，有剩余生命或标记枚数再带一块小牌。没有点击柱子，点的就是画出来的这两块。 */
  private cornerToken(t: Token, def: TokenDef | undefined, ring: string | null) {
    const g = new THREE.Group();
    g.userData.pick = { kind: "token", id: t.id } satisfies Pick;
    const { color, image, plain } = this.tokenFace(t, def);
    const mark = new THREE.Group();
    mark.add(cornerSprite(plain(), color, image, ring));
    const badge = this.tokenBadge(t);
    if (badge) {
      badge.renderOrder = 9;
      mark.add(badge);
    }
    g.userData.mark = mark;
    g.add(mark);
    return g;
  }

  private token(t: Token, def: TokenDef | undefined, scale: number) {
    const g = new THREE.Group();
    const badge = this.tokenBadge(t, scale);
    if (badge) {
      badge.position.y = 0.3;
      g.add(badge);
      g.userData.badge = badge;
    }
    g.userData.pick = { kind: "token", id: t.id } satisfies Pick;
    const { color, image, plain } = this.tokenFace(t, def);
    const hit = hitBox(g, 0.36, 0.36, 0.2);
    const disc = () => {
      const side = new THREE.MeshStandardMaterial({ color: new THREE.Color(color).multiplyScalar(0.55), roughness: 0.6 });
      const top = new THREE.MeshStandardMaterial({ roughness: 0.6 });
      if (image) setFace(top, assetUrl(image), plain);
      else top.map = plain();
      const m = new THREE.Mesh(new THREE.CylinderGeometry(0.33, 0.33, 0.07, 6), [side, top, side]);
      // 圆柱顶面的贴图默认朝右，转 90° 让字和图朝上（朝地图北边）。
      m.rotation.y = Math.PI / 2;
      m.position.y = 0.035;
      m.castShadow = true;
      g.add(m);
    };
    if (def?.model && t.faceUp)
      void loadModel(def.model).then((proto) => {
        if (!g.parent) return;
        this.recast();
        if (!proto) return disc();
        const m = cloneModel(proto, this.paints);
        placeTokenModel(m);
        g.add(m);
        hit.scale.y = Math.max(0.2, (m.userData.size as THREE.Vector3).y * m.scale.y);
        hit.position.y = hit.scale.y / 2;
      });
    else disc();
    return g;
  }

  // ---- 选中、移动范围、视线、部署区、标点 ----

  setMarks({ selectedId, inRange, reach, losLines: los, figures, movingTokenId, doors }: MapViewProps) {
    clearGroup(this.markLayer);
    // 轮末逐枚移动危险标记（#1060）：轮到的那枚外面描一圈，和 2D 的 .token-ring 一样（ZS-031）。
    // 和棋子同格的画在小图标自己的外圈上（setPieces），这里不画，免得套住棋子底座，像是选中了棋子。
    const moving = movingTokenId && this.pieces.get(movingTokenId);
    if (moving && !moving.userData.mark) {
      const ring = new THREE.Mesh(new THREE.RingGeometry(0.38, 0.46, 48), new THREE.MeshBasicMaterial({ color: ink.accent, transparent: true, opacity: 0.95, depthWrite: false }));
      ring.rotation.x = -Math.PI / 2;
      ring.scale.setScalar(moving.scale.x);
      ring.position.copy(moving.userData.at as THREE.Vector3).setY(0.065);
      this.markLayer.add(ring);
    }
    for (const c of reach ?? []) {
      const color = c.strain ? ink.far : c.canEnd ? ink.reach : ink.pass;
      this.markLayer.add(ink.skin ? framedCell(c.x, c.y, color, c.faint || !c.canEnd ? 0.5 : 1) : flatSquare(c.x + 0.06, c.y + 0.06, 0.88, 0.88, color, 0.3, 0.05));
    }
    for (const c of reach ?? []) if (c.cost >= 0) this.markLayer.add(cellNote(c.x, c.y, String(c.cost), extraTags(c)));
    for (const [x1, y1, x2, y2] of los ?? []) {
      const a = new THREE.Vector3(x1, 0.42, y1);
      const b = new THREE.Vector3(x2, 0.42, y2);
      this.markLayer.add(tube(a, b, 0.022, 0xffe08a, true));
    }
    // 棋子脚下的圈：选中的一圈黄，现在打得到的敌人是断成四段的白圈（红的会和红方底座混在一起）。
    for (const f of figures) {
      const chosen = f.id === selectedId;
      if ((!chosen && !inRange?.includes(f.id)) || f.x === null) continue;
      const r = Math.min(f.w, f.h) * 0.5;
      const ring = new THREE.Group();
      const paint = new THREE.MeshBasicMaterial({ color: chosen ? ink.accent : 0xffffff, transparent: true, opacity: 0.95, depthWrite: false });
      if (chosen) ring.add(new THREE.Mesh(new THREE.RingGeometry(r * 0.98, r * 1.12, 48), paint));
      else broken(ring, r, paint);
      ring.rotation.x = -Math.PI / 2;
      const st = this.stack.get(f.id);
      const k = st?.s ?? 1;
      ring.scale.set((k * f.w) / Math.min(f.w, f.h), (k * f.h) / Math.min(f.w, f.h), 1);
      ring.position.set(f.x + f.w / 2 + (st?.dx ?? 0), 0.065, f.y! + f.h / 2 + (st?.dy ?? 0));
      this.markLayer.add(ring);
    }
    // 打得到的物件也是同一种圈。
    for (const id of inRange ?? []) {
      const piece = figures.some((f) => f.id === id) ? undefined : this.pieces.get(id);
      if (!piece) continue;
      const ring = new THREE.Group();
      broken(ring, 0.42, new THREE.MeshBasicMaterial({ color: 0xffffff, transparent: true, opacity: 0.95, depthWrite: false }));
      ring.rotation.x = -Math.PI / 2;
      ring.scale.setScalar(piece.scale.x);
      ring.position.copy(piece.userData.at as THREE.Vector3).setY(0.065);
      this.markLayer.add(ring);
    }
    // 门立着，框画在最上面，不让门板挡住。
    for (const d of doors ?? []) {
      const box = inRange?.includes(d.id) ? doorFrame(d.edgeIds) : null;
      for (const [i, grow] of box ? [[0, 0.03], [1, 0]] : []) {
        for (const b of doorBrackets(box!, 0.08)) {
          const bar = flatSquare(b.x - grow, b.y - grow, b.w + 2 * grow, b.h + 2 * grow, i ? 0xffffff : 0x0b0c0f, 1, 0.07);
          bar.renderOrder = 8 + i / 4;
          (bar.material as THREE.MeshBasicMaterial).depthTest = false;
          this.markLayer.add(bar);
        }
      }
    }
    this.warm();
  }

  /**
   * 待选里带坐标的格子和攻击目标（Table 给的 marks）：和 2D 一样，候选画黄色粗实线，攻击目标画红色准星、四角加粗，外面都压一道深色边，指着的那项更粗更亮。
   * 框比底座顶面略高，露在底座外圈，模型照常挡在前面；只有门的框画在最上面。
   */
  setChoiceMarks(marks: MapViewProps["marks"]) {
    clearGroup(this.choiceLayer);
    const lift = 0.07;
    for (const m of marks ?? []) {
      if (m.pick || m.target) {
        const door = m.edges && doorFrame(m.edges);
        const box = door || { x: m.x + 0.06, y: m.y + 0.06, w: 0.88, h: 0.88 };
        const color = m.target ? (m.hot ? ink.targetHot : ink.target) : m.hot ? ink.pickHot : ink.pick;
        // 门框画在最上面，立着的门板不挡它。准星不能这样画：挨着的几格都是目标时，前一格的粗角会盖住后一格的整个模型，看不出打的是谁。
        const onTop = Boolean(door);
        // 几层叠在同一个高度，按先后画：淡底、浅边、深色边、亮线。
        const put = (order: number, tint: THREE.ColorRepresentation, opacity: number, px: number, py: number, pw: number, ph: number) => {
          const q = flatSquare(px, py, pw, ph, tint, opacity, lift);
          q.renderOrder = (onTop ? 8 : 1) + order / 4;
          if (onTop) (q.material as THREE.MeshBasicMaterial).depthTest = false;
          this.choiceLayer.add(q);
        };
        const { x, y, w, h } = box;
        const t = m.soft ? 0.045 : m.hot ? 0.13 : 0.09;
        /** 往外退 out、宽 t 的一圈边。 */
        const ring = (out: number, t: number) => [
          ...[y - out, y + h + out].map((at) => ({ x: x - out - t / 2, y: at - t / 2, w: w + 2 * out + t, h: t })),
          ...[x - out, x + w + out].map((at) => ({ x: at - t / 2, y: y - out - t / 2, w: t, h: h + 2 * out + t })),
        ];
        const bars = [...ring(0, t), ...(m.target ? cornerBars(box, t) : [])];
        // 准星的底压在棋子的底座上，淡一点，免得看不清是谁。
        if (!m.soft) put(0, color, m.target ? (m.hot ? 0.28 : 0.12) : m.hot ? 0.45 : 0.2, x, y, w, h);
        // 目标站在红色部署区、红边房间里时，靠最外面这道浅边和底色分开。
        if (m.target) for (const b of ring(t / 2 + 0.045, 0.03)) put(1, 0xffe3df, 1, b.x, b.y, b.w, b.h);
        for (const b of bars) put(2, 0x0b0c0f, 1, b.x - 0.03, b.y - 0.03, b.w + 0.06, b.h + 0.06);
        for (const b of bars) put(3, color, 1, b.x, b.y, b.w, b.h);
        continue;
      }
      const [x, y, s] = [m.x + 0.04, m.y + 0.04, 0.92];
      // 站着棋子的落点用可落格的绿色实线，和攻击准星区分开（2D 的 .choice-mark.cell）；目标说的那几个用强调色（.seek）。
      const color = m.seek ? ink.accent : m.cell ? ink.reach : ink.choice;
      this.choiceLayer.add(flatSquare(x, y, s, s, color, m.hot ? 0.28 : 0.1, lift));
      // 线宽、虚线长短按 2D 的描边折成格子比例（一格 48 像素）；实线的横边两头各伸出半个线宽，补上四个角。
      const t = m.hot ? 0.07 : 0.045;
      const [dash, gap, o] = m.hot || m.cell ? [2, 0, t / 2] : [0.21, 0.125, 0];
      for (const [x1, y1, x2, y2] of [
        [x - o, y, x + s + o, y],
        [x + s + o, y + s, x - o, y + s],
        [x + s, y, x + s, y + s],
        [x, y + s, x, y],
      ])
        dashes(this.choiceLayer, x1, y1, x2, y2, t, dash, gap, lift + 0.002, false, color);
    }
    this.warm();
  }

  /** 逐枚放置已选的格子：和 2D 一样红色实线框加淡底，上面写第几枚。框比待选框略小，两种同时出现时都看得见。 */
  setPicked(picked: MapViewProps["picked"]) {
    clearGroup(this.pickLayer);
    const lift = 0.075;
    const t = 0.045;
    for (const p of picked ?? []) {
      const [x, y, s] = [p.x + 0.08, p.y + 0.08, 0.84];
      this.pickLayer.add(flatSquare(x, y, s, s, ink.choice, 0.22, lift));
      for (const [x1, y1, x2, y2] of [
        [x - t / 2, y, x + s + t / 2, y],
        [x + s + t / 2, y + s, x - t / 2, y + s],
        [x + s, y, x + s, y + s],
        [x, y + s, x, y],
      ])
        dashes(this.pickLayer, x1, y1, x2, y2, t, 9, 0, lift + 0.002, false, ink.choice);
      const n = textSprite(String(p.n), "rgba(255,79,69,0.92)");
      n.position.set(p.x + 0.5, lift + 0.01, p.y + 0.5);
      this.pickLayer.add(n);
    }
  }

  /** 刚被击败的棋子：原地画红叉、下面写名字，和 2D 一样；Table 两秒多后撤掉。叉画在模型上面，倒下的位置不会被挡住。 */
  /**
   * 棋子头上冒的字，和倒下的红叉（bursts.ts）。每件只放一次，放完自己清掉；减少动态效果时字不走，停一会儿就收。
   * 头上到状态条下沿 topInset 放不下的，往脚下摞。
   */
  setBursts(bursts: MapViewProps["bursts"], topInset: number) {
    // 撤销以后列表里没有了的，还没放完也收掉。
    const keep = new Set(bursts?.map((b) => b.key));
    for (const o of [...this.burstLayer.children]) if (o.userData.from && !keep.has(o.userData.from)) clearGroup(wrapOne(this.burstLayer, o));
    for (const k of this.burst) if (!keep.has(k)) this.burst.delete(k);
    const still = reducedMotion();
    if (!still) this.fx?.land(bursts, this.burst);
    for (const b of bursts ?? []) {
      if (this.burst.has(b.key)) continue;
      this.burst.add(b.key);
      const [cx, cz, start, life] = [b.x + b.w / 2, b.y + b.h / 2, b.start + b.delay, lifeOf(b)];
      const add = (o: THREE.Object3D, lasts: number, step: (k: number) => void) => {
        o.userData.from = b.key;
        this.addBurst(o, start, lasts, step);
      };
      if (b.cells) {
        const edge = new THREE.Group();
        for (const [x1, y1, x2, y2] of zoneShape(b.cells, ZONE_INSET).segs) dashes(edge, x1, y1, x2, y2, 0.08, 99, 0, 0.1, true, ink.accent);
        const mats = edge.children.map((o) => (o as THREE.Mesh).material as THREE.MeshBasicMaterial);
        add(edge, life, (k) => mats.forEach((x) => (x.opacity = Math.min(1, k * 12, (1 - k) * 3))));
      }
      const text = textSprite(b.text, b.color ?? BURST_PILL[b.kind]);
      if (b.kind === "hurt" || b.kind === "heal" || b.kind === "down") {
        text.userData.px = (text.userData.px as [number, number]).map((n) => n * 1.5);
        sizeBadge(text);
      }
      text.renderOrder = 30 + b.row;
      // 按屏幕上的高度摞，镜头远近都不叠。冒出来那一刻才定摞在哪边，这时镜头要滑去哪里已经知道。
      let base: number | null = null;
      if (b.text) add(text, 1500, (k) => {
        if (base === null) {
          const row = rowAt(b.row, linesAbove(this.restY(cx, 1, cz) + LINE - HEAD_TOP, topInset, LINE));
          base = row < 0 ? 0.09 : 1;
          text.center.set(0.5, 0.5 + (row < 0 ? BELOW - (row + 1) * LINE : -row * LINE) / (text.userData.px as [number, number])[1]);
          text.position.set(cx, base, row < 0 ? b.y + b.h : cz);
        }
        if (!still) text.position.y = base + Math.max(0, k - 0.12) * 0.25;
        text.material.opacity = still ? 1 : Math.min(1, k * 8, (1 - k) * 3.5);
      });
      if (!still && (b.kind === "hurt" || b.kind === "heal")) {
        const flash = flatSquare(b.x + 0.04, b.y + 0.04, b.w - 0.08, b.h - 0.08, b.kind === "hurt" ? ink.choice : 0x46c07a, 0, 0.09);
        // 自己有形状的、面板里已经演过的，红光压低，不抢。
        const glow = (b.fx && this.fx) || !b.text ? 0.22 : 0.75;
        add(flash, 500, (k) => ((flash.material as THREE.MeshBasicMaterial).opacity = glow * (1 - k)));
      }
      // 挨打的棋子原地晃两下；面板里那张牌已经震过的不再晃。
      const piece = b.kind === "hurt" && b.text && !still ? this.pieces.get(b.id) : undefined;
      if (piece)
        add(new THREE.Group(), 360, (k) => {
          this.recast();
          if (!this.slides.has(b.id) && this.down?.pick?.id !== b.id) piece.position.x = (piece.userData.at as THREE.Vector3).x + Math.sin(k * Math.PI * 5) * (1 - k) * 0.09;
        });
      if (b.kind === "down") {
        const cross = new THREE.Group();
        const e = 10 / 48;
        const [x1, y1, x2, y2] = [b.x + e, b.y + e, b.x + b.w - e, b.y + b.h - e];
        dashes(cross, x1, y1, x2, y2, 0.08, 9, 0, 0.09, true, ink.choice);
        dashes(cross, x2, y1, x1, y2, 0.08, 9, 0, 0.09, true, ink.choice);
        if (b.name) {
          const label = textSprite(b.name);
          label.center.set(0.5, 1);
          label.position.set(cx, 0.09, b.y + b.h);
          cross.add(label);
        }
        add(cross, life, () => {});
      }
    }
  }

  /** 落脚时底座前缘压出一小段亮弧，和 2D 一样：每走进一格一下，手机上只有停下那一下；减少动态时不滑，在终点亮一会儿。 */
  private press(id: string, start: number, feet: number[], ms: number) {
    if ((this.pieces.get(id)?.userData.pick as Pick | undefined)?.kind !== "figure") return;
    for (const at of window.matchMedia("(pointer: coarse)").matches ? feet.slice(-1) : feet) {
      const arc = new THREE.Mesh(new THREE.RingGeometry(0.5, 0.6, 24, 1, -Math.PI / 2 - 0.7, 1.4).rotateX(-Math.PI / 2), new THREE.MeshBasicMaterial({ color: 0xa5d8ee, transparent: true, depthWrite: false }));
      const foot = new THREE.Group().add(arc);
      this.addBurst(foot, start + at, ms, (k) => {
        const g = this.pieces.get(id);
        foot.visible = Boolean(g);
        if (!g) return;
        const [w, h] = g.userData.size as [number, number];
        foot.position.set(g.position.x, 0.075, g.position.z);
        foot.scale.set(w * g.scale.x, 1, h * g.scale.x);
        arc.rotation.y = this.controls.getAzimuthalAngle();
        arc.material.opacity = reducedMotion() ? 1 : 1 - k;
      });
    }
  }

  private addBurst(o: THREE.Object3D, start: number, life: number, step: (k: number) => void) {
    o.visible = false;
    o.userData.burst = { start, life, step };
    this.burstLayer.add(o);
  }

  /** 镜头停稳以后，桌面上一点在屏幕上离地图顶多少像素；正滑着时按要滑到的地方算。 */
  private restY(x: number, y: number, z: number) {
    const camera = this.camera.clone();
    if (this.gliding) {
      camera.position.copy(this.gliding.to[0]);
      camera.lookAt(this.gliding.to[1]);
    }
    camera.updateMatrixWorld();
    return ((1 - new THREE.Vector3(x, y, z).project(camera).y) / 2) * this.viewHeight;
  }

  /** 换了皮，让开也是滑过去的，点开详情时图不会跳一下。 */
  giveWay(...at: [cells: { x: number; y: number }[], topInset: number, covers: () => Cover[], beat: undefined, span: { x: number; y: number }[] | undefined]) {
    if (ink.skin) this.glide(() => this.reveal(...at));
    else this.reveal(...at);
  }

  /**
   * 跟着对方看：把刚动过的那几格滑到画面里靠中间的地方，本来就看得清就不动。手机上整张图缩得太小时先拉近，和平面图一样。
   * lines 是每一格头上要摞几行字，上沿跟着多留。
   * keep 是手机上点中一项把镜头带过去：整批候选的取景留着，换一项不会先缩回去再放大。
   */
  follow(cells: { x: number; y: number }[], topInset: number, covers: () => Cover[], lines: number[], keep = false) {
    const { width, height } = this.box.getBoundingClientRect();
    if (!keep) {
      this.span = [];
      this.setSpread(this.span);
    }
    this.glide(() => {
      this.camera.updateMatrixWorld();
      const at = (x: number) => (new THREE.Vector3(x, 0, cells[0].y + 0.5).project(this.camera).x * width) / 2;
      const size = Math.abs(at(cells[0].x + 1) - at(cells[0].x));
      if (size > 0 && size < FOLLOW_CELL) this.camera.position.sub(this.controls.target).multiplyScalar(size / FOLLOW_CELL).add(this.controls.target);
      this.reveal(cells, topInset, covers, { margin: Math.min(width * 0.12, (height - this.bottomInset - topInset) * 0.12), lines });
    });
  }

  /**
   * 待选要点的格子、交战双方被状态条或右下角的骰卡、详情盖住，或出了画面：平移镜头，挪最少的距离露出来。
   * 和 2D 一样只挪不缩放，不算玩家动过镜头；这批格子在屏幕上大到放不下时不挪。
   * topInset 是状态条下沿离地图顶的像素，covers 当场量出盖着地图下沿的几块（见 MapViewProps.dock）。传空的 cells 就是不用再管了。
   * beat 是跟着对方看时才有的（见 follow）。span 是整批候选，cells 只是正指着的那个时按它算要不要看整张。
   */
  reveal(cells: { x: number; y: number }[], topInset: number, covers: () => Cover[], beat?: { margin: number; lines: number[] }, span = cells) {
    // 没有要露的：不打断正在滑的镜头。
    if (!cells.length) {
      [this.revealing, this.span] = [null, []];
      return this.setSpread(this.span);
    }
    if (beat) this.gliding = null;
    else this.land();
    if (!beat) this.setSpread((this.span = span));
    this.revealing = { cells, topInset, covers };
    this.expose(cells, topInset, covers, beat);
  }

  /** 平移镜头，挪最少的距离把这几格露出来。 */
  private expose(cells: { x: number; y: number }[], topInset: number, covers: () => Cover[], beat?: { margin: number; lines: number[] }) {
    const { width, height } = this.box.getBoundingClientRect();
    if (!width || !height) return;
    const blocked = covers();
    const size = { width, height, top: topInset };
    // 透视下近处和远处挪得不一样多，按框中心算一次再复核一次就够准；放不下要拉远镜头时多复核一次。
    for (let pass = 0; pass < 3; pass++) {
      this.camera.updateMatrixWorld();
      const pts = cells.flatMap((c) => [
        [c.x, c.y],
        [c.x + 1, c.y],
        [c.x, c.y + 1],
        [c.x + 1, c.y + 1],
      ]).map(([x, z]) => {
        const v = new THREE.Vector3(x, 0, z).project(this.camera);
        return [((v.x + 1) / 2) * width, ((1 - v.y) / 2) * height];
      });
      const xs = pts.map((p) => p[0]);
      const ys = pts.map((p) => p[1]);
      const box: Frame = [Math.min(...xs), Math.max(...xs), Math.min(...ys), Math.max(...ys)];
      // 跟着看时，站在这几格上的棋子连头顶的编号、生命条和冒的字一起露出来。
      const px = this.cellPx();
      const heads = cells.flatMap((c, i) => [
        ...(beat ? this.heads({ x: c.x, y: c.y, w: 1, h: 1 }).map((p) => this.restY(c.x + 0.5, p.y, c.y + 0.5 + p.z) - p.label(px)) : []),
        ...(beat?.lines[i] ? [this.restY(c.x + 0.5, 1, c.y + 0.5) - HEAD_TOP - (beat.lines[i] - 1) * LINE] : []),
      ]);
      const [dx, dy, zoom] = beat ? followShift(box, Math.min(...heads), size, blocked, beat.margin) : clearShift(box, size, blocked);
      if (zoom < 1) {
        // 放不下就沿视线把镜头拉远（屏幕上的大小大致和距离成反比），下一轮再挪。
        const back = this.camera.position.clone().sub(this.controls.target).multiplyScalar(1 / zoom - 1);
        this.camera.position.add(back);
        this.controls.update();
        continue;
      }
      if (Math.abs(dx) < 1 && Math.abs(dy) < 1) return;
      // 镜头整体平移 a - b 后，原来在 a 的地面点就出现在原来 b 的屏幕位置。
      const r = this.box.getBoundingClientRect();
      const cx = r.left + (Math.min(...xs) + Math.max(...xs)) / 2;
      const cy = r.top + (Math.min(...ys) + Math.max(...ys)) / 2;
      const a = this.groundAt({ clientX: cx, clientY: cy });
      const b = this.groundAt({ clientX: cx + dx, clientY: cy + dy });
      if (!a || !b) return;
      const shift = new THREE.Vector3(a[0] - b[0], 0, a[1] - b[1]);
      this.camera.position.add(shift);
      this.controls.target.add(shift);
      this.controls.update();
    }
  }

  /**
   * 大型棋子转向落点（#252），和 2D 一样：转向后的底座画一圈淡色框，转向钮摆在 (cx, cy)（新占的格子中间）。
   * 几个落点的框会叠在一起，只有钮能点；指着钮时那块底座加亮（hoverRotate）。
   */
  setRotations(rotations: MapViewProps["rotations"]) {
    clearGroup(this.rotateLayer);
    this.rotateFill.clear();
    this.rotateHot = null;
    const t = 0.035;
    for (const r of rotations ?? []) {
      const [x, y, w, h] = [r.x + 0.06, r.y + 0.06, r.w - 0.12, r.h - 0.12];
      for (const [fx, fy, fw, fh] of [
        [x, y, w, t],
        [x, y + h - t, w, t],
        [x, y, t, h],
        [x + w - t, y, t, h],
      ])
        this.rotateLayer.add(flatSquare(fx, fy, fw, fh, 0x5fc98b, 0.55, 0.056));
      const fill = flatSquare(x, y, w, h, 0x5fc98b, 0, 0.054);
      this.rotateFill.set(r.key, fill);
      const knob = rotateKnob(false);
      knob.position.set(r.cx, 0.12, r.cy);
      knob.userData.pick = { kind: "rotate", id: r.key } satisfies Pick;
      this.rotateLayer.add(fill, knob);
    }
  }

  /** 放门、开门（#768），和 2D 一样：起始边画虚线、门边亮一道，都不做深度测试，墙后面也看得见。 */
  setDoorPick(pick: MapViewProps["doorPick"]) {
    clearGroup(this.doorPickLayer);
    this.hoverSlot(null);
    this.slotSpan = pick?.span ?? 1;
    const strip = (id: string, t: number, opacity: number) => {
      const e = edgeSegment(id);
      if (!e) return null;
      const [x1, y1, x2, y2] = e;
      return flatSquare(Math.min(x1, x2) - t / 2, Math.min(y1, y2) - t / 2, Math.abs(x2 - x1) + t, Math.abs(y2 - y1) + t, ink.accent, opacity, 0.06);
    };
    for (const id of pick?.glow ?? []) {
      const m = strip(id, 0.3, 0.45);
      if (!m) continue;
      (m.material as THREE.MeshBasicMaterial).depthTest = false;
      m.renderOrder = 8;
      this.doorPickLayer.add(m);
    }
    for (const id of pick?.slots ?? []) {
      const e = edgeSegment(id);
      const hit = strip(id, 0.3, 0);
      if (!e || !hit) continue;
      dashes(this.doorPickLayer, e[0], e[1], e[2], e[3], 0.05, 0.14, 0.1, 0.06, true, ink.accent);
      hit.userData.pick = { kind: "slot", id } satisfies Pick;
      this.doorPickLayer.add(hit);
    }
  }

  private hoverSlot(id: string | null) {
    if (id === this.slotHot) return;
    this.slotHot = id;
    this.wake();
    clearGroup(this.slotPreview);
    const s = id ? doorSpan(id, this.slotSpan) : null;
    if (!s) return;
    const [x1, y1, x2, y2] = s;
    const horizontal = y1 === y2;
    const len = Math.hypot(x2 - x1, y2 - y1);
    const m = new THREE.Mesh(
      new THREE.BoxGeometry(horizontal ? len : 0.12, 0.5, horizontal ? 0.12 : len),
      new THREE.MeshBasicMaterial({ color: 0xffc45c, transparent: true, opacity: 0.6, depthWrite: false }),
    );
    m.position.set((x1 + x2) / 2, FLOOR + 0.25, (y1 + y2) / 2);
    this.slotPreview.add(m);
  }

  private hoverRotate(key: string | null) {
    if (key === this.rotateHot) return;
    this.rotateHot = key;
    this.wake();
    for (const [k, fill] of this.rotateFill) (fill.material as THREE.MeshBasicMaterial).opacity = k === key ? 0.22 : 0;
    for (const o of this.rotateLayer.children) {
      const pick = o.userData.pick as Pick | undefined;
      if (pick?.kind !== "rotate") continue;
      const s = o as THREE.Sprite;
      s.material.map?.dispose();
      s.material.dispose();
      s.material = rotateKnob(pick.id === key).material;
    }
  }

  /** 部署区和 2D 一样：开局还没人上图、或者正拖着棋子时才显示；zonesPinned 时一直显示。 */
  updateZones() {
    const p = this.latest.current;
    const show = p.zonesPinned || this.externalDrag || Boolean(this.down?.moved && this.down.pick?.kind === "figure") || p.figures.every((f) => f.x === null);
    const key = show ? JSON.stringify(p.deployZones) : "";
    if (this.zoneLayer.userData.key === key) return;
    this.zoneLayer.userData.key = key;
    this.wake();
    clearGroup(this.zoneLayer);
    if (!show) return;
    const colors = seatColors(this.box);
    // 和 2D 一样：一块阵营色的淡底，加一圈实线轮廓（WebGL 线宽固定 1 像素，轮廓用细长条画）。
    for (const z of p.deployZones) {
      const { rects, segs } = zoneShape(z.cells, ZONE_INSET);
      for (const [x, y, w, h] of rects) this.zoneLayer.add(flatSquare(x, y, w, h, colors[z.seat], 0.2, 0.045));
      const t = 0.05;
      for (const [x1, y1, x2, y2] of segs)
        this.zoneLayer.add(flatSquare(Math.min(x1, x2) - t / 2, Math.min(y1, y2) - t / 2, Math.abs(x2 - x1) + t, Math.abs(y2 - y1) + t, colors[z.seat], 0.9, 0.047));
    }
  }

  /**
   * 场景区域：轮廓和 2D 一样往格子里多缩一些。点线抬到困难地形（高约 0.12）上面，压在碎石格里的区域也看得见；
   * 名字的字不做深度测试，棋子挡不住。
   */
  setRegions(regions: MapRegion[] | undefined) {
    clearGroup(this.regionLayer);
    const inset = ZONE_INSET * 3;
    for (const r of regions ?? []) {
      if (!r.cells.length) continue;
      for (const [x1, y1, x2, y2] of zoneShape(r.cells, inset).segs) dashes(this.regionLayer, x1, y1, x2, y2, 0.05, 0.05, 0.08, 0.13, false, ink.region);
      const [lx, ly] = r.labelAt ?? regionLabelAt(r.cells);
      const label = textSprite(r.name);
      label.center.set(0, 0.5);
      label.position.set(lx + inset, 0.06, ly + inset);
      this.regionLayer.add(label);
    }
  }

  /**
   * 地形和通行例外（#184），和 2D 一样：一组格子沿外圈画虚线，有例外的墙、门、阻挡边沿边画虚线。
   * 边上的虚线不做深度测试，被墙挡着也看得见。每块提示铺一层透明的底，鼠标停上去在地图上显示说明（hoverHint）。
   */
  setHints({ hints, reach }: MapViewProps) {
    clearGroup(this.hintLayer);
    for (const h of hints ?? []) {
      if (h.cells?.length) {
        const { rects, segs } = zoneShape(h.cells, ZONE_INSET * 2);
        for (const [x, y, w, hh] of rects) this.hintLayer.add(hintHit(flatSquare(x, y, w, hh, ink.hint, 0, 0.048), h.text));
        // 困难地形实线描一圈，角上写多花几点。
        for (const [x1, y1, x2, y2] of segs)
          if (h.tag) dashes(this.hintLayer, x1, y1, x2, y2, 0.05, 99, 0, 0.05, false, ink.rough);
          else dashes(this.hintLayer, x1, y1, x2, y2, 0.035, 0.12, 0.1, 0.05, false);
        if (h.tag && !reach) {
          const [x, y] = regionLabelAt(h.cells);
          this.hintLayer.add(cellNote(x, y, null, [h.tag]));
        }
      }
      const e = h.edgeId ? edgeSegment(h.edgeId) : null;
      if (e) {
        const [x1, y1, x2, y2] = e;
        dashes(this.hintLayer, x1, y1, x2, y2, 0.06, 0.1, 0.1, 0.05, true);
        const t = 0.3;
        this.hintLayer.add(hintHit(flatSquare(Math.min(x1, x2) - t / 2, Math.min(y1, y2) - t / 2, Math.abs(x2 - x1) + t, Math.abs(y2 - y1) + t, ink.hint, 0, 0.048), h.text));
      }
    }
  }

  /** 鼠标停在提示上：说明写进地图的悬停提示（浏览器原生的 title），离开就清掉。指着转向钮时写它要花几点（knob），盖过下面那格的提示。 */
  private hoverHint(at: { clientX: number; clientY: number }, knob?: string) {
    this.ray.setFromCamera(this.ndc(at), this.camera);
    const hit = this.ray.intersectObjects(this.hintLayer.children.filter((o) => o.userData.hint), false)[0];
    const text = knob ?? (hit?.object.userData.hint as string | undefined) ?? "";
    if (this.box.title !== text) this.box.title = text;
  }

  /** 拖动路线：从起点沿格子中心连成一串虚线，松手就清掉。 */
  private showTrail(cells: [number, number][] | null) {
    this.wake();
    clearGroup(this.trailLayer);
    if (!cells || cells.length < 2) return;
    for (let i = 1; i < cells.length; i++) {
      const [ax, ay] = cells[i - 1];
      const [bx, by] = cells[i];
      dashes(this.trailLayer, ax + 0.5, ay + 0.5, bx + 0.5, by + 0.5, 0.11, 0.14, 0.11, 0.07, false, ink.accent);
    }
  }

  /** Alt 点格子标点：在格子上放一圈从小到大扩散、渐隐的光环。 */
  setPings(pings: Ping[]) {
    const ids = new Set(pings.map((p) => p.id));
    for (const p of pings) {
      if (this.pingStart.has(p.id)) continue;
      this.pingStart.set(p.id, performance.now());
      const m = new THREE.Mesh(new THREE.RingGeometry(0.36, 0.5, 48), new THREE.MeshBasicMaterial({ color: p.seat ? seatColors(this.box)[p.seat] : ink.accent, transparent: true, depthWrite: false, side: THREE.DoubleSide }));
      m.rotation.x = -Math.PI / 2;
      m.position.set(p.x + 0.5, 0.08, p.y + 0.5);
      m.userData.ping = p.id;
      this.pingLayer.add(m);
    }
    for (const id of [...this.pingStart.keys()]) if (!ids.has(id)) this.pingStart.delete(id);
  }

  /** 对方刚才走的路和打的人：贴着地面，虚线是走，实线是打，起点和被打的一方脚下各一个圈。 */
  setFoeTrail(trail: FoeTrail | null | undefined) {
    clearGroup(this.foeLayer);
    if (!trail) return;
    const color = seatColors(this.box)[trail.seat];
    const ring = ([x, y]: [number, number], r: number) => {
      const m = new THREE.Mesh(new THREE.RingGeometry(r, r + 0.06, 40), new THREE.MeshBasicMaterial({ color, transparent: true, opacity: 0.85, depthWrite: false }));
      m.rotation.x = -Math.PI / 2;
      m.position.set(x, 0.06, y);
      this.foeLayer.add(m);
    };
    for (const m of trail.moves) {
      ring(m.from, m.r * 0.6);
      for (const t of legs(m)) dashes(this.foeLayer, t.x1, t.y1, t.x2, t.y2, 0.07, 0.16, 0.1, 0.06, false, color);
    }
    const t = trail.shot && trimmed(trail.shot);
    if (t) dashes(this.foeLayer, t.x1, t.y1, t.x2, t.y2, 0.07, 99, 0, 0.065, false, color);
    if (trail.shot) ring(trail.shot.to, trail.shot.r);
  }

  /**
   * 这一步的短动画：棋子沿路走过来或落下、门板沉下去、掉血数字往上冒，和 2D 的时长一样。只动画面，点击照常按新位置。
   * 撤销时 moments 变成空的，还在走的立刻停在新位置。
   */
  play(m: Moments | null | undefined) {
    if (!m) {
      for (const id of this.slides.keys()) this.settle(id);
      this.slides.clear();
      this.fx?.stop();
    }
    if (!m || performance.now() - m.at > BURST_MS) return;
    if (reducedMotion()) {
      for (const v of m.moved) this.press(v.id, performance.now(), [0], 600);
      return;
    }
    const slide = (s: Slide, drop: number, late = 0) => {
      const g = this.pieces.get(s.id);
      if (!g || this.down?.pick?.id === s.id) return;
      const before = this.slides.get(s.id);
      const now = performance.now();
      const next = resumed(s, before ? along(before, Math.min(1, Math.max(0, now - before.start) / before.ms)) : null);
      // 新的演法里走路、开火、冒字都从同一刻数起。
      const start = (m.lights ? m.at : now) + late;
      this.slides.set(s.id, { ...next, start, drop });
      if (!drop) this.press(s.id, start, footfalls(next), 90);
      const [x, z] = next.trail[0];
      g.position.copy(g.userData.at as THREE.Vector3).add(new THREE.Vector3(x, drop, z));
    };
    for (const v of m.moved) if (v.id !== this.dropped) slide(v, 0);
    for (const id of m.placed) if (!m.late || id !== this.dropped) slide({ id, trail: [[0, 0], [0, 0]], ms: SLIDE_MS }, 0.9, m.late?.[id]);
    this.dropped = null;
    const keep = new Set([...m.doors, ...(m.lights ?? [])].map((x) => x.key));
    for (const k of this.lit) if (!keep.has(k)) this.lit.delete(k);
    for (const d of m.doors) {
      const e = edgeSegment(d.edgeId);
      if (!e || this.lit.has(d.key)) continue;
      const flat = e[1] === e[3];
      const panel = new THREE.Mesh(new THREE.BoxGeometry(flat ? 0.94 : 0.12, 0.5, flat ? 0.12 : 0.94), new THREE.MeshStandardMaterial({ color: 0xb8722a, roughness: 0.45, metalness: 0.35 }));
      panel.position.set((e[0] + e[2]) / 2, FLOOR + 0.25, (e[1] + e[3]) / 2);
      this.lit.add(d.key);
      this.addBurst(panel, d.at, m.lights ? 240 : BURST_MS, (k) => (panel.position.y = FLOOR + 0.25 - k * k * 0.5));
    }
    for (const l of m.lights ?? []) {
      if (this.lit.has(l.key)) continue;
      this.lit.add(l.key);
      if (l.fx && this.fx) {
        this.fx.shoot(l);
        continue;
      }
      const g = new THREE.Group();
      if (l.line) dashes(g, ...l.line[0], ...l.line[1], 0.1, 99, 0, 0.12, true, ink.choice);
      if (l.box) for (const [x1, y1, x2, y2] of outline(l.box)) dashes(g, x1, y1, x2, y2, 0.09, 99, 0, 0.1, true, ink.accent);
      const mats = g.children.map((o) => (o as THREE.Mesh).material as THREE.MeshBasicMaterial);
      this.addBurst(g, l.at, l.ms, (k) => mats.forEach((x) => (x.opacity = Math.min(1, (1 - k) * 2))));
    }
  }

  private animateMoments(now: number) {
    if (this.slides.size) this.recast();
    for (const [id, s] of this.slides) {
      const g = this.pieces.get(id);
      const k = Math.min(1, Math.max(0, (now - s.start) / s.ms));
      if (!g || this.down?.pick?.id === id) this.slides.delete(id);
      else {
        const [x, z] = along(s, k);
        const at = g.userData.at as THREE.Vector3;
        g.position.set(at.x + x, at.y + s.drop * (1 - k) ** 2, at.z + z);
        if (k === 1) this.slides.delete(id);
      }
    }
    for (const o of [...this.burstLayer.children]) {
      const { start, life, step } = o.userData.burst as { start: number; life: number; step: (k: number) => void };
      const k = (now - start) / life;
      if (k >= 1) clearGroup(wrapOne(this.burstLayer, o));
      else if (k >= 0) {
        o.visible = true;
        step(k);
      }
    }
  }

  private animatePings(now: number) {
    for (const m of [...this.pingLayer.children] as THREE.Mesh[]) {
      const start = this.pingStart.get(m.userData.ping as number);
      // 一次扩散 1.2 秒，重复两次后消失；标点从列表里移除时也一起消失。
      const t = start === undefined ? 3 : (now - start) / 1200;
      if (t >= 2) {
        this.pingLayer.remove(m);
        m.geometry.dispose();
        (m.material as THREE.Material).dispose();
        continue;
      }
      const k = t % 1;
      m.scale.setScalar(0.4 + k * 1.4);
      (m.material as THREE.MeshBasicMaterial).opacity = 1 - k;
    }
  }

  // ---- 指针 ----

  private ndc(e: { clientX: number; clientY: number }) {
    const r = this.box.getBoundingClientRect();
    return new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
  }

  /** 点到的是什么。亮着的格子先接点击，挡在前面、又不用选的棋子和标记让开。 */
  private pick(e: { clientX: number; clientY: number }): Pick | null {
    const pick = this.pieceAt(e);
    if (pick?.kind !== "figure" && pick?.kind !== "token") return pick;
    const { aim, figures, tokens } = this.latest.current;
    return givesWay(aim, this.cellAt(e), pick.id, figures.find((f) => f.id === pick.id) ?? tokens.find((t) => t.id === pick.id)) ? null : pick;
  }

  /** 右键和长按：不管现在在挑什么，指着谁就看谁的资料。 */
  private inspect(e: { clientX: number; clientY: number }) {
    const pick = this.pieceAt(e);
    if (pick?.kind !== "figure" && pick?.kind !== "token") return;
    if (this.down) this.down.held = true;
    this.latest.current.onInspect?.({ kind: pick.kind, id: pick.id });
  }
  private holding = 0;
  /** 右键按下的位置：没挪开就松手才是看资料，按着拖是转镜头。 */
  private right: { x: number; y: number } | null = null;

  private pieceAt(e: { clientX: number; clientY: number }): Pick | null {
    this.ray.setFromCamera(this.ndc(e), this.camera);
    // 转向钮画在最上层，先认它。
    const knob = this.ray.intersectObjects(this.rotateLayer.children.filter((o) => o.userData.pick), false)[0];
    if (knob && this.latest.current.onRotate) return knob.object.userData.pick as Pick;
    // 放门的起始边也先认（#768），和 2D 一样压在棋子上面：站在门边的棋子不挡点。
    const slot = this.ray.intersectObjects(this.doorPickLayer.children.filter((o) => o.userData.pick), false)[0];
    if (slot && this.latest.current.onDoorSlot) return slot.object.userData.pick as Pick;
    // 头顶的编号和生命条也画在最上层、模型挡不住，指着它就认它所属的棋子。
    // 屏幕窄时 2 号的编号会压在 1 号的底座上，以前点编号“2”实际选中了 1 号（审计 TAU-025）。
    // 编号先认：生命条贴图四周有透明边，和邻居的编号叠着时按编号算。
    // 再认和棋子同格的标记：画在棋子上面，棋子的点击柱子高，斜着看会挡住它。
    // three 只按整块方形贴图算命中，六边形外的透明角要自己排除，好让露出来的棋子点得到、拖得动。
    const shown = this.pieceLayer.children.filter((g) => g.visible);
    const huds = shown.map((g) => g.userData.hud as Hud | undefined).filter((h) => h !== undefined);
    const badge =
      this.ray.intersectObjects(huds.filter((h) => h.tag.visible).map((h) => h.tag), false)[0] ??
      this.ray.intersectObjects(huds.filter((h) => h.bar.visible).map((h) => h.bar), false)[0] ??
      this.ray
        .intersectObjects(shown.flatMap((g) => (g.userData.mark as THREE.Group | undefined)?.children ?? []), false)
        .find((h) => !h.object.userData.hexagon || inHexagon(h.uv!.x, h.uv!.y));
    for (let o: THREE.Object3D | null = badge?.object ?? null; o; o = o.parent) if (o.userData.pick) return o.userData.pick as Pick;
    const boxes = this.pieceLayer.children.map((g) => g.userData.hit as THREE.Object3D).filter(Boolean);
    const hit = this.ray.intersectObjects(boxes, false)[0];
    if (hit?.object.parent?.userData.pick) return hit.object.parent.userData.pick as Pick;
    if (this.latest.current.onDoorClick) {
      const hits = this.ray.intersectObjects(this.doorLayer.children, false);
      const door = hits.find((h) => h.object.userData.pick)?.object;
      if (door) {
        // 点击范围比门板高、比门板厚，斜着看会盖住门后大半格，连格心也盖住。那一格是要点的亮格时，
        // 只有点在看得见的门板上或门线边上才算门（RE-014）；这次能选的门照旧先认门。
        const pick = door.userData.pick as Pick;
        const { aim } = this.latest.current;
        const at = this.groundAt(e);
        const far = at && (pick.id.startsWith("h") ? Math.abs(at[1] - door.position.z) : Math.abs(at[0] - door.position.x)) > DOOR_GRIP;
        const spare = far && !hits.some((h) => h.object.userData.door === pick.id) && !aim?.edges.includes(pick.id);
        if (!spare || !onLitCell(aim, this.cellAt(e))) return pick;
      }
    }
    return null;
  }

  /**
   * 点中的棋子底座落在哪一格：射线打在棋子的点击柱上，取那一点的平面位置，再收进它的占格。
   * 不用桌面平面求交：模型有高度，斜着看时平面上的那一格常常在棋子后面。
   */
  private figureCellAt(e: { clientX: number; clientY: number }, id: string): { x: number; y: number } | undefined {
    const f = this.latest.current.figures.find((x) => x.id === id);
    const piece = this.pieceLayer.children.find((g) => (g.userData.pick as Pick | undefined)?.id === id);
    const box = piece?.userData.hit as THREE.Object3D | undefined;
    if (!f || f.x === null || f.y === null || !box) return undefined;
    this.ray.setFromCamera(this.ndc(e), this.camera);
    const hit = this.ray.intersectObject(box, false)[0];
    if (!hit) return undefined;
    const clamp = (v: number, from: number, n: number) => Math.min(from + n - 1, Math.max(from, Math.floor(v)));
    return { x: clamp(hit.point.x, f.x, f.w), y: clamp(hit.point.z, f.y, f.h) };
  }

  /** 屏幕坐标落在桌面上的位置（以格为单位，带小数）。 */
  private groundAt(e: { clientX: number; clientY: number }): [number, number] | null {
    this.ray.setFromCamera(this.ndc(e), this.camera);
    const p = this.ray.ray.intersectPlane(this.groundPlane, new THREE.Vector3());
    return p ? [p.x, p.z] : null;
  }

  /** 屏幕坐标落在哪一格；不在地图上返回 null。 */
  cellAt(e: { clientX: number; clientY: number }): [number, number] | null {
    const p = this.groundAt(e);
    const map = this.latest.current.map;
    if (!p) return null;
    const x = Math.floor(p[0]);
    const y = Math.floor(p[1]);
    if (x < 0 || y < 0 || x >= map.width || y >= map.height) return null;
    return [x, y];
  }

  showGhost(cell: [number, number] | null, w = 1, h = 1) {
    this.wake();
    this.ghost.visible = cell !== null;
    if (!cell) return;
    this.ghost.scale.set(w, h, 1);
    this.ghost.position.set(cell[0] + w / 2, 0.06, cell[1] + h / 2);
  }

  /** 把棋子、标记摆回桌面上的位置，同格散开的偏移也算在内。正被拖着的不动。 */
  private settle(id: string) {
    const g = this.pieces.get(id);
    if (g && this.down?.pick?.id !== id) g.position.copy(g.userData.at as THREE.Vector3);
    this.recast();
  }

  /** 这次按下不算数：拖起来的放回去，不交落点，也不当点击。 */
  private cancelDrag() {
    clearTimeout(this.holding);
    const id = this.down?.pick?.id;
    this.down = null;
    this.showGhost(null);
    this.showTrail(null);
    this.updateZones();
    if (id) this.settle(id);
  }

  /** 系统手势、来电打断时没有 pointerup。 */
  private onLost = () => {
    this.cancelDrag();
    this.controls.enabled = true;
  };

  /** 拖不动的标记（没给 onTokenDrop）：按着它滑是转动、挪动镜头，和按着空地一样；没滑就是点它。 */
  private fixedToken = (pick: Pick) => pick.kind === "token" && !this.latest.current.onTokenDrop;

  private onDown = (e: PointerEvent) => {
    this.calm = null;
    this.right = e.button === 2 ? { x: e.clientX, y: e.clientY } : null;
    if (e.button !== 0) return;
    this.point(null);
    // 第二根手指落下就不拖了，和 2D 一样（ZS-033）。先按住的是空地时镜头没停，接着就能双指缩放。
    if (this.down || !e.isPrimary) return this.cancelDrag();
    const pick = this.pick(e);
    this.down = { x: e.clientX, y: e.clientY, pick, moved: false, cell: null };
    const at = { clientX: e.clientX, clientY: e.clientY };
    if (e.pointerType !== "mouse") this.holding = window.setTimeout(() => this.down && !this.down.moved && this.inspect(at), HOLD_MS);
    // 只给单格棋子记路线：大棋子按哪一格算步子说不清，照旧只交落点（和 2D 一样）。
    const p = this.latest.current;
    const f = pick?.kind === "figure" && pick.id === p.routeFigureId ? p.figures.find((g) => g.id === pick.id) : undefined;
    if (f && f.x !== null && f.y !== null && f.w * f.h === 1) Object.assign(this.down, { from: [f.x, f.y], route: [], firm: new Set<string>() });
    if (pick && !this.fixedToken(pick)) {
      this.controls.enabled = false;
      this.box.setPointerCapture(e.pointerId);
    }
  };

  private onMove = (e: PointerEvent) => {
    const d = this.down;
    if (!d) return this.queueHover(e);
    if (!d.moved && Math.hypot(e.clientX - d.x, e.clientY - d.y) < 4) return;
    if (!d.moved) {
      d.moved = true;
      this.updateZones();
    }
    if (!d.pick || d.pick.kind === "door" || d.pick.kind === "rotate" || d.pick.kind === "slot" || this.fixedToken(d.pick)) return;
    // 有待选时不让拖（和 2D 一样）：棋子留在原地，松手也不交落点。
    if (this.latest.current.dragLocked) return;
    d.cell = this.cellAt(e);
    const f = this.latest.current.figures.find((x) => x.id === d.pick!.id);
    const w = f?.w ?? 1;
    const h = f?.h ?? 1;
    const b = d.cell && this.latest.current.landing?.(...d.cell);
    const at: [number, number] | null = b ? [b.x, b.y] : d.cell;
    this.showGhost(at, w, h);
    const g = this.pieces.get(d.pick.id);
    if (g && at) g.position.set(at[0] + w / 2, 0.25, at[1] + h / 2);
    this.recast();
    if (d.from && d.route && d.firm && d.cell) {
      d.route = extendRoute(this.latest.current.map, d.from, d.route, d.cell, d.firm, this.latest.current.movementLinks, f?.owner);
      // 鼠标离格子中心不到三分之一格，算真的走进了这格，拉直时不去掉它。
      const at = this.groundAt(e);
      if (at && Math.hypot(at[0] - d.cell[0] - 0.5, at[1] - d.cell[1] - 0.5) < 0.33) d.firm.add(`${d.cell[0]},${d.cell[1]}`);
      const { map, movementLinks, bothRoutes } = this.latest.current;
      // 拖着走画的是拖过的那条。
      this.walkLayer.visible = false;
      this.trailLayer.visible = true;
      this.showTrail(routeOpen(map, d.from, d.route, f, movementLinks, bothRoutes) ? [d.from, ...d.route] : null);
    }
  };

  /** 鼠标停在棋子上显示抓手、停在门上显示手指，提示这里能操作。每帧最多算一次。 */
  /** 挑占好几格的棋子放哪：画出鼠标指着的那种落法占的整个底座，没指着就画已经看好的那一处。 */
  showLanding(over = this.over) {
    this.over = over;
    const { landing, landed } = this.latest.current;
    const b = (over && landing?.(...over)) ?? landed;
    this.showGhost(b ? [b.x, b.y] : null, b?.w, b?.h);
    const key = b ? `${b.x},${b.y},${b.w},${b.h},${b.note ?? ""}` : "";
    if (key === this.landKey) return;
    this.landKey = key;
    clearGroup(this.noteLayer);
    if (b?.note) {
      const s = textSprite(b.note);
      s.position.set(b.x + b.w / 2, 0.08, b.y + b.h / 2);
      this.noteLayer.add(s);
    }
    this.latest.current.onLand?.(b ?? null);
  }
  private landKey = "";

  /** 从落点打得到谁，画法和 2D 一样：红线连过去，他脚下一圈；要靠特殊行动的画虚线，每个行动的名字写一次。 */
  setStrikes(strikes: MapViewProps["strikes"]) {
    clearGroup(this.strikeLayer);
    for (const s of strikes ?? []) {
      const t = trimmed(s);
      if (t) dashes(this.strikeLayer, t.x1, t.y1, t.x2, t.y2, 0.08, s.by ? 0.2 : 99, s.by ? 0.13 : 0, 0.075, true, ink.target);
      // 垫在这条路的花费下面，不从数字上穿过去。
      for (const o of this.strikeLayer.children) if (o.renderOrder === 8) o.renderOrder = 6;
      const ring = new THREE.Mesh(new THREE.RingGeometry(s.r, s.r + 0.09, 40), new THREE.MeshBasicMaterial({ color: ink.target, transparent: true, opacity: 0.95, depthWrite: false }));
      ring.rotation.x = -Math.PI / 2;
      ring.position.set(s.to[0], 0.07, s.to[1]);
      this.strikeLayer.add(ring);
      if (!s.by || !s.named || !t) continue;
      const word = textSprite(s.by);
      word.position.set(t.x1 + (t.x2 - t.x1) * (s.mid ?? 0.5), 0.1, t.y1 + (t.y2 - t.y1) * (s.mid ?? 0.5));
      this.strikeLayer.add(word);
    }
  }

  /** 要走的路，和 2D 一样：每步花几点，沿途会碰上什么。有它就不画只有线的那条。 */
  setWalk(walk: MapViewProps["walk"]) {
    clearGroup(this.walkLayer);
    this.walkLayer.visible = true;
    this.trailLayer.visible = !walk;
    if (!walk) return;
    const legsOf = (line: [number, number][], dash: number, gap: number) => {
      for (let i = 1; i < line.length; i++) dashes(this.walkLayer, ...line[i - 1], ...line[i], 0.1, dash, gap, 0.07, false, ink.accent);
    };
    legsOf(walk.line, 99, 0);
    legsOf(walk.rest, 0.14, 0.11);
    // 字朝着镜头、大小不变。rise：往屏幕上方抬几个自己那么高，让开底下的花费和棋子。
    const say = (x: number, y: number, text: string, pill: string, rise = 0) => {
      const s = textSprite(text, pill);
      s.position.set(x, 0.1, y);
      s.center.set(0.5, 0.5 - rise);
      this.walkLayer.add(s);
      return s;
    };
    // 花费垫在棋子头顶的血条下面。写着原因的差不多和格子一样宽，往上让一点，不压右下角的步数。
    for (const c of walk.costs) say(c.x + (c.why ? 0.45 : 0.27), c.y, c.why ? `${c.why} ${c.cost}` : String(c.cost), c.why ? "rgba(176,104,20,0.96)" : "rgba(18,25,28,0.9)", c.why ? 0.4 : 0).renderOrder = 7;
    for (const f of walk.flags) say(f.x, f.y, f.text, f.sure ? "rgba(200,50,31,0.96)" : "rgba(18,25,28,0.94)", 1.3);
  }

  /** 鼠标指着能走到的格子：画出会走的路线（和 2D 一样），换了一格才重画。 */
  showRoute(over = this.over) {
    this.over = over;
    const key = over && this.latest.current.routeTo ? over.join() : "";
    if (key === this.routeKey) return;
    this.routeKey = key;
    this.showTrail((over && this.latest.current.routeTo?.(...over)) ?? null);
  }
  private routeKey = "";

  private onLeave = () => {
    this.showLanding(null);
    this.showRoute(null);
    this.point(null);
  };

  /** 能走的路变了：丢掉画着的，重新按指着的格子画。 */
  resetRoute() {
    if (this.down) return;
    this.showTrail(null);
    this.routeKey = "";
    this.showRoute();
  }

  /** 滚轮一缩放，指着的东西就挪了位置：名字先收起，鼠标再动按新位置写。 */
  private onZoom = () => this.point(null);

  private pointed = "";
  /** 鼠标指着的棋子、标记或门换了就说一声，旁边写出名字。 */
  private point(pick: Pick | null, at?: { clientX: number; clientY: number }) {
    const named = pick && at && (pick.kind === "figure" || pick.kind === "token" || pick.kind === "door") ? { kind: pick.kind, id: pick.id } : null;
    const key = named ? `${named.kind}:${named.id}` : "";
    if (this.pointed === key) return;
    this.pointed = key;
    this.warm();
    if (!named) return this.latest.current.onPoint?.(null);
    const box = this.box.getBoundingClientRect();
    this.latest.current.onPoint?.({ ...named, x: at!.clientX - box.left, y: Math.min(at!.clientY - box.top - 14, this.plateTop(named.id)) });
  }

  private queueHover(e: PointerEvent) {
    if (this.hoverQueued) return;
    this.hoverQueued = true;
    const at = { clientX: e.clientX, clientY: e.clientY };
    const mouse = e.pointerType === "mouse";
    requestAnimationFrame(() => {
      this.hoverQueued = false;
      if (this.down) return;
      if (mouse && this.latest.current.landing) this.showLanding(this.cellAt(at));
      if (mouse && this.latest.current.routeTo) this.showRoute(this.cellAt(at));
      const pick = this.pick(at);
      this.box.style.cursor = pick ? (pick.kind === "door" || pick.kind === "rotate" || pick.kind === "slot" || this.fixedToken(pick) ? "pointer" : "grab") : "";
      this.hoverRotate(pick?.kind === "rotate" ? pick.id : null);
      this.hoverSlot(pick?.kind === "slot" ? pick.id : null);
      if (mouse) this.point(pick, at);
      // 名字旁边已经带上这格的说明，原生提示就不再写一遍。
      this.hoverHint(at, pick?.kind === "rotate" ? this.latest.current.rotations?.find((r) => r.key === pick.id)?.title : this.pointed ? "" : undefined);
    });
  }

  private onUp = (e: PointerEvent) => {
    clearTimeout(this.holding);
    if (e.button === 2) {
      if (this.right && Math.hypot(e.clientX - this.right.x, e.clientY - this.right.y) < 4) {
        this.stayPut();
        this.inspect(e);
      }
      this.right = null;
      return;
    }
    const d = this.down;
    this.down = null;
    this.controls.enabled = true;
    if (d && !d.moved) this.stayPut();
    this.showLanding();
    this.showTrail(null);
    this.routeKey = "";
    this.updateZones();
    if (!d || (d.held && !d.moved)) return;
    const p = this.latest.current;
    const mods = { altKey: e.altKey, shiftKey: e.shiftKey };
    if (!d.pick) {
      if (d.moved) return;
      const cell = this.cellAt(e);
      if (cell) p.onCellClick(cell[0], cell[1], mods);
      else p.onSelectFigure(null, mods);
      return;
    }
    if (d.pick.kind === "door" || d.pick.kind === "rotate" || d.pick.kind === "slot") {
      if (d.moved) return;
      // 标点、测距时门和转向钮当普通格子，和 2D 一样（审计 TAU-026）。
      if (lookingClick(mods, p.selectedId, p.figures)) {
        const cell = this.cellAt(e);
        if (cell) p.onCellClick(cell[0], cell[1], mods);
      } else if (d.pick.kind === "door") {
        const cell = this.cellAt(e);
        p.onDoorClick?.(d.pick.id, cell ? { x: cell[0], y: cell[1] } : undefined);
      }
      else if (d.pick.kind === "slot") p.onDoorSlot?.(d.pick.id);
      else p.onRotate?.(d.pick.id);
      return;
    }
    if (!d.moved) {
      if (d.pick.kind === "figure") p.onSelectFigure(d.pick.id, mods, this.figureCellAt(e, d.pick.id));
      else p.onSelectToken?.(d.pick.id, mods);
      return;
    }
    if (d.cell) {
      this.dropped = d.pick.id;
      if (d.pick.kind === "figure") p.onFigureDrop(d.pick.id, d.cell[0], d.cell[1], d.route);
      else p.onTokenDrop?.(d.pick.id, d.cell[0], d.cell[1]);
    }
    // 服务器不接受这一步时位置不会变，过一会儿按最新状态摆回去。
    const id = d.pick.id;
    window.setTimeout(() => this.settle(id), 1200);
  };
}

/** clearGroup 按"组的子物体"清理；只清一个物体时先把它包进临时组。 */
function wrapOne(parent: THREE.Object3D, child: THREE.Object3D) {
  parent.remove(child);
  const tmp = new THREE.Group();
  tmp.add(child);
  return tmp;
}

// ---------- React 外壳 ----------

export function MapView3D(props: MapViewProps) {
  const boxRef = useRef<HTMLDivElement>(null);
  const boardRef = useRef<Board3D | null>(null);
  const latest = useRef(props);
  latest.current = props;
  const [ready, setReady] = useState(false);

  useEffect(() => {
    const b = new Board3D(boxRef.current!, latest);
    boardRef.current = b;
    setReady(true);
    return () => {
      b.dispose();
      boardRef.current = null;
    };
  }, []);

  const { map } = props;
  // 服务器每次推状态都是新对象；只有地图真的变了才重建地图层：换图、开关门、门被摧毁（边整条拿掉）或撤销摧毁、
  // 揭示隐藏区域（格子、贴图和四周的边一起回来，#592）。
  // 以前只看开着的边：关着的门被摧毁后开着的边没变，门板一直立着，撤销后又补不回来（审计 TAU-098）。
  // 一张图几百条边、几十行地形，每次拼一遍字符串的开销可以忽略。
  const mapKey = [
    map.id,
    map.edges.map((e) => `${e.id}${e.kind === "door" ? (e.open ? "+" : "-") : ""}`).join(","),
    map.terrain.join("/"),
    map.images?.length ?? 0,
  ].join(":");
  useEffect(() => {
    if (ready) boardRef.current?.setMap(latest.current.map, mapKey);
  }, [ready, mapKey]);

  useEffect(() => {
    if (ready) boardRef.current?.setOverlay(latest.current.map, props.overlay);
  }, [ready, mapKey, props.overlay]);

  // 只看会画出来的门状态，推送来新对象但锁和伤害没变时不重画。
  const doorKey = (props.doors ?? [])
    .filter((d) => !d.open && (d.shut || d.health !== null))
    .map((d) => `${d.id}:${d.shut}:${d.health}:${d.damage}`)
    .join(",");
  useEffect(() => {
    if (ready) boardRef.current?.setDoorBadges(latest.current.doors ?? []);
  }, [ready, doorKey, mapKey]);

  useEffect(() => {
    if (ready) boardRef.current?.setPieces(latest.current);
  }, [ready, props.figures, props.tokens, props.units, props.tokenDefs, props.groupsActivated, props.conditions, props.deployZones, props.zonesPinned, props.movingTokenId]);

  useEffect(() => {
    if (ready) boardRef.current?.setMarks(latest.current);
  }, [ready, props.selectedId, props.inRange?.join(), props.reach, props.losLines, props.figures, props.tokens, props.movingTokenId]);

  // 待选标记按内容比较：指着状态条上的选项时只有 hot 变，推送来同样的标记时不重建。
  const marksKey = JSON.stringify(props.marks ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setChoiceMarks(latest.current.marks);
  }, [ready, marksKey]);

  // 已选落点也按内容比较，和 2D 画同一份数据。
  const pickedKey = JSON.stringify(props.picked ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setPicked(latest.current.picked);
  }, [ready, pickedKey]);

  // 排在 setPieces 后面：棋子先摆到新位置，再从旧位置滑过来。
  useEffect(() => {
    if (ready) boardRef.current?.play(props.moments);
  }, [ready, props.moments]);
  useEffect(() => {
    if (ready) boardRef.current?.setBursts(props.bursts, latest.current.topInset ?? 0);
  }, [ready, props.bursts]);
  const trailKey = JSON.stringify(props.foeTrail ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setFoeTrail(latest.current.foeTrail);
  }, [ready, trailKey]);

  const hudSpace = props.hudSpace ?? 0;
  const topInset = props.topInset ?? 0;
  const turnKey = props.turnKey ?? "";
  const [bottomInset, sideInset] = [props.bottomInset ?? 0, props.sideInset ?? 0];
  const settled = Boolean(props.settled);
  const homeKey = props.home?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  const placeHud = () => boardRef.current?.setHud(hudSpace, topInset, turnKey, settled, homeKey, bottomInset, sideInset);
  useEffect(() => {
    if (ready) placeHud();
  }, [ready, hudSpace, topInset, turnKey, props.glide, settled, homeKey, bottomInset, sideInset]);

  // 待选格子、交战双方被状态条或骰卡、详情盖住时挪镜头（和 2D 一样，盖住的那块变了再挪一次）。
  const focusKey = props.focus?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  const spanKey = props.focusSpan?.map((c) => `${c.x},${c.y}`).join(" ") ?? "";
  const dockKey = props.dock?.key ?? "";
  const showFocus = () => {
    const [cells, covers] = [focusKey ? (latest.current.focus ?? []) : [], () => latest.current.dock?.measure() ?? []];
    if (ready && (latest.current.glide || latest.current.bring) && cells.length) boardRef.current?.follow(cells, topInset, covers, cells.map((c) => linesOver(latest.current.bursts ?? [], c)), Boolean(latest.current.bring));
    else if (ready) boardRef.current?.giveWay(cells, topInset, covers, undefined, latest.current.focusSpan);
  };
  const dueling = Boolean(props.duel?.length);
  // 刚打完那一下由 closeUp 退回去以后再露，免得镜头在半路跳一下。
  useEffect(() => {
    if (!dueling && !boardRef.current?.near) showFocus();
  }, [ready, focusKey, spanKey, topInset, dockKey, props.bring]);

  const duelKey = JSON.stringify(props.duel ?? null);
  useEffect(() => {
    if (!ready) return;
    if (dueling) return boardRef.current?.closeUp(props.duel!);
    // 从确认换到掷骰中间会空一下，等一等再退，镜头不来回晃。
    const wait = window.setTimeout(() => boardRef.current?.closeUp(null, () => (placeHud(), showFocus())), 150);
    return () => window.clearTimeout(wait);
  }, [ready, duelKey]);

  // 刚切过来：排在露格子、推近后面，没有它们才轮到正盯着的那枚。
  useEffect(() => {
    const { keep } = latest.current;
    if (ready && keep) boardRef.current?.keep([keep, { x: keep.x + keep.w - 1, y: keep.y + keep.h - 1 }], () => latest.current.dock?.measure() ?? []);
  }, [ready]);

  // 复位视角（顶栏按钮）。
  useEffect(() => {
    const ref = props.resetView;
    if (!ref) return;
    ref.current = () => boardRef.current?.home();
    return () => {
      ref.current = null;
    };
  }, [props.resetView]);

  // WASD 平移。
  useWasdPan((x, y, dt) => boardRef.current?.pan(x, y, dt));

  // 转动视角（顶栏按钮）。
  useEffect(() => {
    const ref = props.turnView;
    if (!ref) return;
    ref.current = (cw) => boardRef.current?.turn(cw);
    return () => {
      ref.current = null;
    };
  }, [props.turnView]);

  // 转向落点按内容比较，推送来同样的落点时不重建。
  const rotationKey = JSON.stringify(props.rotations ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setRotations(latest.current.rotations);
  }, [ready, rotationKey, mapKey]);

  useEffect(() => {
    if (ready) boardRef.current?.setPings(props.pings);
  }, [ready, props.pings]);

  // 放门、开门的位置按内容比较，推送来同样的位置时不重建。
  const doorPickKey = JSON.stringify(props.doorPick ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setDoorPick(latest.current.doorPick);
  }, [ready, doorPickKey, mapKey]);

  // 区域随场景变（抽任务后换场景），名字的位置随棋子走动变（labelAt），按内容比较。
  const regionKey = JSON.stringify(props.regions ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setRegions(latest.current.regions);
  }, [ready, regionKey]);

  // 换了朝向、看好了位置或这次落位结束：预览跟着变。
  useEffect(() => {
    if (ready) boardRef.current?.showLanding();
  }, [ready, props.landing, props.landed]);

  useEffect(() => {
    if (ready) boardRef.current?.setStrikes(latest.current.strikes);
  }, [ready, props.strikes]);

  useEffect(() => {
    if (ready) boardRef.current?.setWalk(latest.current.walk);
  }, [ready, props.walk]);

  // 走了一步、换了要看的范围：原来那条路线不作数，按现在指着的格子重画。
  useEffect(() => {
    if (ready) boardRef.current?.resetRoute();
  }, [ready, props.routeTo]);

  // 提示按内容比较，推送来同样的提示时不重建。
  const hintKey = JSON.stringify(props.hints ?? null);
  useEffect(() => {
    if (ready) boardRef.current?.setHints(latest.current);
  }, [ready, hintKey, !props.reach]);

  // 交进来的东西变了就补画，不挑是哪一样。
  useEffect(() => boardRef.current?.wake());

  const setExternalDrag = (on: boolean) => {
    const b = boardRef.current;
    if (!b || b.externalDrag === on) return;
    b.externalDrag = on;
    b.updateZones();
  };

  return (
    <div
      className="map map-3d"
      ref={boxRef}
      // 和 2D 一样：选区盖到棋盘上时，按下不当成拖文字。
      onDragStart={(e) => e.preventDefault()}
      // 从侧栏备战区把棋子拖进地图（HTML 拖放）。
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes("text/x-figure")) return;
        e.preventDefault();
        setExternalDrag(true);
        boardRef.current?.showGhost(boardRef.current.cellAt(e));
      }}
      onDragLeave={() => {
        setExternalDrag(false);
        boardRef.current?.showGhost(null);
      }}
      onDrop={(e) => {
        const id = e.dataTransfer.getData("text/x-figure");
        setExternalDrag(false);
        boardRef.current?.showGhost(null);
        if (!id) return;
        e.preventDefault();
        const cell = boardRef.current?.cellAt(e);
        if (cell) props.onFigureDrop(id, cell[0], cell[1]);
      }}
    >
    </div>
  );
}
