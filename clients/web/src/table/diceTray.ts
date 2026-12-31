// 屏幕里的立体骰子：攻击骰从左边扔进来，防御骰从右边，落定时朝上的就是服务器给的那一面。
// 只管画。整页共用一份画布，哪个面板打开就挂到哪个面板里，不用每次攻击都重建一次显卡环境。

import * as THREE from "three";
import { RoomEnvironment } from "three/examples/jsm/environments/RoomEnvironment.js";
import { RoundedBoxGeometry } from "three/examples/jsm/geometries/RoundedBoxGeometry.js";
import type { DieDef, DieFace } from "../api/types";
import { isLight } from "./DicePanel";
import { stampGlyph, type GlyphKind } from "./glyphs";

/** side：-1 是攻击骰，1 是防御骰，0 是检定（摆在正中）。faded 是结果被拿掉的骰子。 */
export type TrayDie = { def: DieDef | undefined; face: number; side: -1 | 0 | 1; faded: boolean };
/** 骰子落定后在画布里的位置，按画布宽高的百分比。 */
export type DieSpot = { left: number; top: number; width: number; height: number };

const EDGE = 1.25;
/** 相邻两颗的中心隔多远。看得见侧面，套上重掷的框以后还要有缝。 */
const STEP = 2.1;
const FOV = 26;
const EYE = new THREE.Vector3(0, 6.9, 1.5);
const LOOK = new THREE.Vector3(0, 0, -0.05);
const FONT = '700 74px "Saira Condensed"';
const GLYPHS = ["damage", "surge", "block", "evade", "dodge"] as const satisfies readonly GlyphKind[];
/** 骰面上几个符号怎么摆，n 个时各在哪；下面写着距离时往上挪。再多就缩小排成两行。 */
const SPOTS: Record<number, [number, number][]> = { 1: [[128, 128]], 2: [[84, 92], [172, 164]], 3: [[128, 80], [78, 166], [178, 166]] };
const SPOTS_UP: Record<number, [number, number][]> = { 1: [[128, 96]], 2: [[78, 98], [178, 98]] };

const textures = new Map<string, THREE.Texture>();

function faceTexture(color: string, face: DieFace | undefined): THREE.Texture {
  const key = `${color} ${JSON.stringify(face ?? null)}`;
  const had = textures.get(key);
  if (had) return had;
  const size = 256;
  const el = document.createElement("canvas");
  el.width = el.height = size;
  const c = el.getContext("2d")!;
  const ink = isLight(color) ? "#1b1c20" : "#fff";
  c.fillStyle = color;
  c.fillRect(0, 0, size, size);
  c.fillStyle = ink;
  c.textAlign = "center";
  if (!face || face.label) {
    c.font = '700 56px "PingFang SC", "Microsoft YaHei", sans-serif';
    c.fillText(face?.label ?? "?", 128, 148, 220);
  } else {
    const marks = GLYPHS.flatMap((k) => Array<GlyphKind>(face[k] ?? 0).fill(k));
    const n = marks.length;
    const up = Boolean(face.accuracy);
    const at = (up ? SPOTS_UP : SPOTS)[n] ?? marks.map((_, i): [number, number] => [52 + (i % 3) * 76, (up ? 58 : 84) + Math.floor(i / 3) * 76]);
    marks.forEach((k, i) => stampGlyph(c, k, at[i][0], at[i][1], n === 1 ? 126 : n === 2 ? 96 : up ? 66 : 80, ink, color));
    if (face.accuracy) {
      c.font = `${FONT}, sans-serif`;
      c.textAlign = "left";
      c.fillText(String(face.accuracy), 134, 236);
      stampGlyph(c, "accuracy", 104, 210, 46, ink, color);
    }
  }
  const t = new THREE.CanvasTexture(el);
  t.colorSpace = THREE.SRGBColorSpace;
  t.anisotropy = 8;
  textures.set(key, t);
  return t;
}

const vec = (v: number[]) => new THREE.Vector3(...(v as [number, number, number]));
/** 方块六个面的朝向，和贴图上边对着哪；顺序同 BoxGeometry 的材质。 */
const FACE = [[1, 0, 0], [-1, 0, 0], [0, 1, 0], [0, -1, 0], [0, 0, 1], [0, 0, -1]].map(vec);
const TOP = [[0, 1, 0], [0, 1, 0], [0, 0, -1], [0, 0, 1], [0, 1, 0], [0, 1, 0]].map(vec);
const UP = new THREE.Vector3(0, 1, 0);

/** 让第 k 面朝上、字正对着看的人，再歪一点点才像真扔出来的。 */
function faceUp(k: number, twist: number) {
  const q = new THREE.Quaternion().setFromUnitVectors(FACE[k], UP);
  const top = TOP[k].clone().applyQuaternion(q);
  return new THREE.Quaternion().setFromAxisAngle(UP, Math.atan2(top.x, -top.z) + twist).multiply(q);
}

/** faded 是结果被拿掉的骰子，半透明。 */
const paint = (map: THREE.Texture, faded: boolean) =>
  new THREE.MeshPhysicalMaterial({ map, roughness: 0.32, clearcoat: 0.6, clearcoatRoughness: 0.25, transparent: faded, opacity: faded ? 0.28 : 1 });

type Thrown = { mesh: THREE.Mesh; end: THREE.Vector3; rest: THREE.Quaternion; from: THREE.Vector3; axis: THREE.Vector3; spin: number; land: number };

class DiceTray {
  readonly canvas = document.createElement("canvas");
  private renderer = new THREE.WebGLRenderer({ canvas: this.canvas, alpha: true, antialias: true });
  private scene = new THREE.Scene();
  private camera = new THREE.PerspectiveCamera(FOV, 3, 0.1, 60);
  private shape = new RoundedBoxGeometry(EDGE, EDGE, EDGE, 5, 0.17);
  private dice: Thrown[] = [];
  private frame = 0;
  /** 编译好的着色器跟着材质走，材质全扔了就要重编；这两份一直留着。 */
  private kept: THREE.Mesh[] = [];

  /** 开桌后先把骰面画好、着色器编译好，一种骰子歇一下。等到第一次掷骰才做的话，面板打开那一下会卡三分之一秒。 */
  async warm(defs: DieDef[]) {
    if (this.kept.length || !defs.length) return;
    this.kept = [false, true].map((faded) => new THREE.Mesh(this.shape, paint(faceTexture(defs[0].color, defs[0].faces[0]), faded)));
    for (const m of this.kept) await this.renderer.compileAsync(m, this.camera, this.scene);
    for (const d of defs) {
      for (const f of d.faces) this.renderer.initTexture(faceTexture(d.color, f));
      await new Promise((k) => setTimeout(k, 40));
    }
  }

  constructor() {
    const { renderer, scene, camera } = this;
    renderer.setPixelRatio(Math.min(2, devicePixelRatio));
    renderer.shadowMap.enabled = true;
    renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    renderer.toneMapping = THREE.ACESFilmicToneMapping;
    scene.environment = new THREE.PMREMGenerator(renderer).fromScene(new RoomEnvironment(), 0.04).texture;
    scene.environmentIntensity = 0.38;
    camera.position.copy(EYE);
    camera.lookAt(LOOK);
    const sun = new THREE.DirectionalLight(0xfff2dd, 2.6);
    sun.position.set(-4, 9, 4);
    sun.castShadow = true;
    sun.shadow.mapSize.set(1024, 1024);
    Object.assign(sun.shadow.camera, { left: -9, right: 9, top: 5, bottom: -5 });
    sun.shadow.radius = 6;
    const floor = new THREE.Mesh(new THREE.PlaneGeometry(40, 20), new THREE.ShadowMaterial({ opacity: 0.45 }));
    floor.rotation.x = -Math.PI / 2;
    floor.receiveShadow = true;
    scene.add(sun, floor);
  }

  /** 摆上这几颗。land 里有的从外面扔进来，写着从 start 起第几毫秒落定；别的原地不动。返回各颗落定后的位置。 */
  show(list: TrayDie[], land: ReadonlyMap<number, number> | null, start: number): DieSpot[] {
    this.clear();
    const { clientWidth: w, clientHeight: h } = this.canvas;
    if (!w || !h) return [];
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
    this.camera.updateMatrixWorld();
    const half = Math.tan((FOV * Math.PI) / 360) * EYE.length() * this.camera.aspect;
    // 骰子有高度，朝上那面离镜头近、显得更靠外，按那一面留边。
    const room = half * 0.82 - 0.75;
    // 攻击骰靠左、防御骰靠右，中间至少空出一颗半；所有骰子同一个间距，摆不下就一起缩小。只有一边时摆中间。
    const [left, right] = [list.filter((d) => d.side !== 1), list.filter((d) => d.side === 1)];
    const split = left.length > 0 && right.length > 0;
    const units = split ? left.length + right.length - 0.5 : Math.max(1, list.length - 1);
    const step = Math.min(STEP, (2 * room) / units);
    const edge = room - 0.3 * (2 * room - units * step);
    this.dice = list.map((d, i) => {
      const mates = d.side === 1 ? right : left;
      const n = mates.indexOf(d);
      const size = step / STEP;
      const x = !split ? (n - (mates.length - 1) / 2) * step : d.side === 1 ? edge - (right.length - 1 - n) * step : n * step - edge;
      const faces = d.def?.faces ?? [];
      // 朝上的放在第一面，其余五面照骰子的别的面依次贴。
      const others = faces.filter((_, n) => n !== d.face);
      const material = Array.from({ length: 6 }, (_, k) => paint(faceTexture(d.def?.color ?? "#777777", k === 0 ? faces[d.face] : (others[(k - 1) % Math.max(1, others.length)] ?? faces[d.face])), d.faded));
      const mesh = new THREE.Mesh(this.shape, material);
      mesh.castShadow = !d.faded;
      mesh.scale.setScalar(size);
      this.scene.add(mesh);
      const from = d.side || (i % 2 ? 1 : -1);
      const again = land !== null && land.size < list.length;
      return {
        mesh, land: land?.get(i) ?? 0, end: new THREE.Vector3(x, (EDGE * size) / 2, 0),
        // 重掷的那几颗从原地抛起来，第一次掷的从自己那一边飞进来。
        from: again ? new THREE.Vector3(x, 3.2, 1.2) : new THREE.Vector3(from * (half + 3), 3.4, 2.4),
        // 歪多少按第几颗定死：滚完重画一遍时不会再动一下。
        rest: faceUp(0, (((i * 37 + d.face * 13) % 10) / 10 - 0.45) * 0.3),
        axis: new THREE.Vector3(Math.random() - 0.5, Math.random() - 0.5, -from).normalize(), spin: 11 + Math.random() * 5,
      };
    });
    const last = Math.max(0, ...this.dice.map((d) => d.land));
    const tick = () => {
      const now = performance.now() - start;
      this.pose(now);
      if (now < last) this.frame = requestAnimationFrame(tick);
    };
    tick();
    return this.dice.map((d) => this.spot(d));
  }

  clear() {
    cancelAnimationFrame(this.frame);
    for (const { mesh } of this.dice) {
      this.scene.remove(mesh);
      for (const m of mesh.material as THREE.Material[]) m.dispose();
    }
    this.dice = [];
  }

  /** 落下弹三次，边滚边停。 */
  private pose(now: number) {
    const roll = new THREE.Quaternion();
    for (const d of this.dice) {
      const u = d.land ? Math.min(1, now / d.land) : 1;
      const e = 1 - (1 - u) ** 2.6;
      d.mesh.position.lerpVectors(d.from, d.end, e);
      d.mesh.position.y = d.end.y + Math.abs(Math.cos(u * Math.PI * 2.5)) * 3 * (1 - u) ** 2.2;
      roll.setFromAxisAngle(d.axis, d.spin * (1 - e));
      d.mesh.quaternion.copy(roll).multiply(d.rest);
    }
    this.renderer.render(this.scene, this.camera);
  }

  private spot(d: Thrown): DieSpot {
    const size = EDGE * d.mesh.scale.x;
    // 八个角在画面上最靠外的四边：看得见侧面，框要把侧面也套进去。
    const corners = [-1, 1].flatMap((x) => [-1, 1].flatMap((y) => [-1, 1].map((z) => new THREE.Vector3(x, y, z).multiplyScalar(size * 0.46).applyQuaternion(d.rest).add(d.end).project(this.camera))));
    const xs = corners.map((c) => (c.x + 1) * 50);
    const ys = corners.map((c) => (1 - c.y) * 50);
    const [x0, x1, y0, y1] = [Math.min(...xs), Math.max(...xs), Math.min(...ys), Math.max(...ys)];
    return { left: (x0 + x1) / 2, top: (y0 + y1) / 2, width: x1 - x0, height: y1 - y0 };
  }
}

let made: Promise<DiceTray> | null = null;
/** 骰面上的数字用网页字体，先等它装好再画贴图，装不上就用系统字体。画不了立体图时是失败，由调用方改用平面骰子。 */
export const diceTray = () => (made ??= document.fonts.load(FONT).catch(() => {}).then(() => new DiceTray()));
export type { DiceTray };
