// 立体图上的出手和落点：形状见 fx.tsx。面片和贴图挂上地图时就备好，演的时候只挪、只缩放、只改透明度，不现造。

import * as THREE from "three";
import type { Burst } from "./bursts";
import { FX, fxOf, LAND, phoneWide, roomFor, type FxKind } from "./fx";
import type { Light } from "./moments";

/** 贴着地画：出手的高一点，压在棋子的底座上面。 */
const [LOW, HIGH] = [0.075, 0.18];
const PEAK = 0.86;
/** 短尾最长几格、多宽；刀弧多厚、横着多长。 */
const BOLT = { long: 0.72, wide: 0.28 };
const SLASH = { long: 0.34, wide: 0.74 };

type Task = { start: number; ms: number; kind: FxKind; mesh?: THREE.Mesh<THREE.PlaneGeometry, THREE.MeshBasicMaterial>; step: (m: THREE.Mesh, k: number) => number };

/** 前一段亮起来，后一段暗下去，中间亮着。 */
const glow = (k: number, up: number, down: number) => PEAK * Math.min(1, k / up, (1 - k) / down);

function draw(kind: FxKind, box: Element, phone: boolean): THREE.CanvasTexture {
  const c = document.createElement("canvas");
  c.width = kind === "bolt" || kind === "slash" ? 128 : 64;
  c.height = 64;
  const g = c.getContext("2d")!;
  g.lineCap = g.lineJoin = "round";
  const cs = getComputedStyle(box);
  for (const l of FX[kind]) {
    if (phone && l.wide) continue;
    const path = new Path2D(l.d);
    const stroke = (ink: string, w: number, opacity = 1) => {
      g.globalAlpha = opacity;
      g.strokeStyle = g.fillStyle = cs.getPropertyValue(ink).trim();
      g.lineWidth = w;
      g.stroke(path);
      if (l.fill) g.fill(path);
    };
    if (!l.opacity) stroke("--fx-ink", l.w + 4);
    stroke(l.ink, l.w, l.opacity);
  }
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

export class MapFx {
  readonly root = new THREE.Group();
  private phone = phoneWide();
  private faces: Record<FxKind, THREE.CanvasTexture>;
  private shape = new THREE.PlaneGeometry(1, 1).rotateX(-Math.PI / 2);
  private tasks: Task[] = [];

  constructor(box: Element) {
    this.faces = Object.fromEntries((Object.keys(FX) as FxKind[]).map((k) => [k, draw(k, box, this.phone)])) as Record<FxKind, THREE.CanvasTexture>;
    // 出手的一两处加上落点的几处，够同时亮着的用。
    for (let i = 0; i < roomFor(this.phone) + (this.phone ? 1 : 2); i++) {
      const m = new THREE.Mesh(this.shape, new THREE.MeshBasicMaterial({ map: this.faces.arc, transparent: true, depthWrite: false, toneMapped: false }));
      m.visible = false;
      m.renderOrder = 6;
      this.root.add(m);
    }
  }

  /** 出手：短尾从打人的那边飞到目标跟前就停，刀弧在两个人中间横着划过去。line 的两头已经让开了底座。 */
  shoot({ line, fx, at, ms }: Light) {
    const [[x1, y1], [x2, y2]] = line!;
    const [dx, dy] = [x2 - x1, y2 - y1];
    const far = Math.hypot(dx, dy);
    const [ux, uy] = [dx / far, dy / far];
    const add = (step: Task["step"], long: number, wide: number) =>
      this.tasks.push({ start: at, ms, kind: fx!, step: (m, k) => {
        m.rotation.y = -Math.atan2(uy, ux);
        m.scale.set(long, 1, wide);
        return step(m, k);
      } });
    if (fx === "slash") {
      const [cx, cy] = [x2 - ux * 0.07, y2 - uy * 0.07];
      add((m, k) => {
        const side = this.phone ? 0 : (k - 0.5) * 0.18;
        m.position.set(cx - uy * side, HIGH, cy + ux * side);
        return glow(k, 0.25, 0.4);
      }, SLASH.long, SLASH.wide);
    } else {
      // 贴着打的没有地方飞，只在枪口亮一下。
      const long = far < 0.24 ? 0.14 : Math.min(BOLT.long, far * 0.55);
      add((m, k) => {
        const on = far < 0.24 ? far / 2 : long / 2 + (far - long) * k;
        m.position.set(x1 + ux * on, HIGH, y1 + uy * on);
        return glow(k, 0.15, 0.15);
      }, long, BOLT.wide);
    }
  }

  /** 落在格子上的。done 里记着的演过了，不再演。 */
  land(bursts: Burst[] | undefined, done: Set<string>) {
    for (const b of fxOf(bursts, roomFor(this.phone))) {
      if (done.has(b.key)) continue;
      const { ms, from, to } = LAND[b.fx];
      this.tasks.push({ start: b.start + b.delay, ms, kind: b.fx, step: (m, k) => {
        m.position.set(b.x + b.w / 2, LOW, b.y + b.h / 2);
        m.rotation.y = 0;
        m.scale.set(b.w, 1, b.h).multiplyScalar(from + (to - from) * Math.min(1, k / 0.65));
        return glow(k, 0.15, 0.5);
      } });
    }
  }

  /** 每帧一次；没有要演的立刻返回。来晚了的（页面刚切回来）不补。 */
  step(now: number) {
    if (!this.tasks.length) return;
    this.tasks = this.tasks.filter((t) => {
      const k = (now - t.start) / t.ms;
      if (k < 0) return true;
      if (k < 1 && !t.mesh) {
        t.mesh = (this.root.children as NonNullable<Task["mesh"]>[]).find((m) => !m.visible);
        if (t.mesh) Object.assign(t.mesh.material, { map: this.faces[t.kind] }), (t.mesh.visible = true);
      }
      if (t.mesh && k < 1) t.mesh.material.opacity = t.step(t.mesh, k);
      else if (t.mesh) t.mesh.visible = false;
      return Boolean(t.mesh) && k < 1;
    });
  }

  /** 撤销了：还没演完的都收掉。 */
  clear() {
    for (const t of this.tasks) if (t.mesh) t.mesh.visible = false;
    this.tasks = [];
  }

  dispose() {
    this.clear();
    for (const m of this.root.children as NonNullable<Task["mesh"]>[]) m.material.dispose();
    this.shape.dispose();
    for (const t of Object.values(this.faces)) t.dispose();
  }
}
