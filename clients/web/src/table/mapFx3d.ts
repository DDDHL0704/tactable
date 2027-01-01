// 立体图上的出手和落点：形状见 fx.tsx。面片和贴图挂上地图时就备好，演的时候只挪、只缩放、只改透明度，不现造。

import * as THREE from "three";
import type { Burst } from "./bursts";
import { AIL, boltLong, FX, fxOf, LAND, phoneWide, roomFor, SWING, type Ail, type Body, type FxKind, type Landed, type Opened } from "./fx";
import type { Light } from "./moments";

/** 画在多高：棋子的底座占满一格，要压在它上面。 */
const HIGH = 0.18;
/** 一直画在脚下的：贴着底座顶面。 */
const LOW = 0.075;
const PEAK = 0.95;
const BODIES: Body[] = ["focused", "hidden", "wounded"];
const FLAT = new THREE.PlaneGeometry(1, 1).rotateX(-Math.PI / 2);

/** key 是落点的，和冒字的是同一件；出手的没有。 */
type Task = { key?: string; start: number; ms: number; face: THREE.Texture; mesh?: THREE.Mesh<THREE.PlaneGeometry, THREE.MeshBasicMaterial>; step: (m: THREE.Mesh, k: number) => number };

/** 前一段亮起来，后一段暗下去，中间亮着。 */
const glow = (k: number, up: number, down: number) => PEAK * Math.min(1, k / up, (1 - k) / down);

function sheet(width: number) {
  const c = document.createElement("canvas");
  c.width = width;
  c.height = 64;
  return c;
}
function texture(c: HTMLCanvasElement) {
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

function draw(kind: FxKind, box: Element, phone: boolean): THREE.CanvasTexture {
  const c = sheet(kind === "bolt" || kind === "slash" ? 128 : 64);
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
  return texture(c);
}

/** 状态的小牌，和平面图的 AilShape 一个样子。 */
function drawAil({ color, text }: Ail, box: Element): THREE.CanvasTexture {
  const c = sheet(64);
  const g = c.getContext("2d")!;
  const cs = getComputedStyle(box);
  g.beginPath();
  g.roundRect(AIL.x, AIL.y, AIL.size, AIL.size, 5);
  g.fillStyle = color;
  g.strokeStyle = cs.getPropertyValue("--fx-ink").trim();
  g.lineWidth = 4;
  g.fill();
  g.stroke();
  g.fillStyle = "#0d0f11";
  g.font = `800 ${AIL.font}px ${cs.fontFamily}`;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(text, AIL.x + AIL.size / 2, AIL.y + AIL.size / 2 + 1);
  return texture(c);
}

/** 棋子脚下一直画着的专注、隐匿、负伤（fx.tsx）。减少动态效果时也有，所以不放在 MapFx 里。 */
export class BodyMarks {
  private paint: Record<Body, THREE.MeshBasicMaterial>;

  constructor(box: Element) {
    const phone = phoneWide();
    this.paint = Object.fromEntries(BODIES.map((k) => [k, new THREE.MeshBasicMaterial({ map: draw(k, box, phone), transparent: true, depthWrite: false, toneMapped: false })])) as typeof this.paint;
  }

  /** 换成这几种；没变就不动。w、h 是占几格。 */
  wear(piece: THREE.Group, bodies: Body[], w: number, h: number) {
    const was = piece.userData.bodies as THREE.Group | undefined;
    if ((was?.name ?? "") === bodies.join()) return;
    was?.removeFromParent();
    const now = new THREE.Group();
    now.name = bodies.join();
    for (const k of bodies) {
      const m = new THREE.Mesh(FLAT, this.paint[k]);
      m.userData.shared = true;
      m.renderOrder = 5;
      now.add(m);
    }
    now.scale.set(w, 1, h);
    now.position.y = LOW;
    piece.userData.bodies = now;
    piece.add(now);
  }

  dispose() {
    for (const m of Object.values(this.paint)) m.map!.dispose(), m.dispose();
  }
}

/** 缺口总在朝着镜头的左下角。长条的底座转了会伸出去，不转。 */
export const facing = (w: number, h: number, turn: number) => (w === h ? turn : 0);

export class MapFx {
  readonly root = new THREE.Group();
  private phone = phoneWide();
  private faces: Record<FxKind, THREE.CanvasTexture>;
  /** 掉过血的状态才画一张，留着下次用。 */
  private ails = new Map<string, THREE.CanvasTexture>();
  private shape = new THREE.PlaneGeometry(1, 1).rotateX(-Math.PI / 2);
  private tasks: Task[] = [];
  private turn = 0;

  constructor(private box: Element) {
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
  shoot({ line, box, fx, at, ms }: Light) {
    if (fx === "lid") return void this.tasks.push(this.stamp(box!, fx, at, ms, this.faces.lid));
    const [[x1, y1], [x2, y2]] = line!;
    const [dx, dy] = [x2 - x1, y2 - y1];
    const far = Math.hypot(dx, dy);
    const [ux, uy] = [dx / far, dy / far];
    const add = (step: Task["step"], long: number, wide: number) =>
      this.tasks.push({ start: at, ms, face: this.faces[fx!], step: (m, k) => {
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
      }, SWING.slash.long, SWING.slash.wide);
    } else {
      const long = boltLong(far);
      add((m, k) => {
        const on = far < long ? far / 2 : long / 2 + (far - long) * k;
        m.position.set(x1 + ux * on, HIGH, y1 + uy * on);
        return glow(k, 0.15, 0.15);
      }, long, SWING.bolt.wide);
    }
  }

  /** 落在格子上的。done 里记着的演过了，不再演；撤销以后单子里没有了的收掉。 */
  land(bursts: Burst[] | undefined, done: Set<string>) {
    const keep = new Set(bursts?.map((b) => b.key));
    this.drop((t) => t.key !== undefined && !keep.has(t.key));
    for (const b of fxOf(bursts, roomFor(this.phone))) {
      if (done.has(b.key)) continue;
      this.tasks.push({ ...this.stamp(b, b.fx, b.start + b.delay, LAND[b.fx].ms, b.fx === "ail" ? this.ail(b.ail!) : this.faces[b.fx]), key: b.key });
    }
  }

  private ail(ail: Ail) {
    const key = `${ail.color} ${ail.text}`;
    if (!this.ails.has(key)) this.ails.set(key, drawAil(ail, this.box));
    return this.ails.get(key)!;
  }

  /** 盖在一块底座上的一下。 */
  private stamp({ x, y, w, h }: NonNullable<Light["box"]>, kind: Landed | Body | Opened, start: number, ms: number, face: THREE.Texture): Task {
    const { from, to, up = 0 } = LAND[kind];
    const body = BODIES.some((b) => b === kind);
    // 分得出上下的几样也朝着镜头摆。
    const faces = body || kind === "ail" || kind === "spike" || kind === "spill";
    return { start, ms, face, step: (m, k) => {
      const on = Math.min(1, k / 0.65);
      const turn = faces ? facing(w, h, this.turn) : 0;
      const low = up * (1 - on);
      m.position.set(x + w / 2 + Math.sin(turn) * low, body ? LOW : HIGH, y + h / 2 + Math.cos(turn) * low);
      m.rotation.y = turn;
      m.scale.set(w, 1, h).multiplyScalar(from + (to - from) * on);
      return glow(k, 0.15, 0.5);
    } };
  }

  /** 还有没演完的，接着要下一帧。 */
  get busy() {
    return this.tasks.length > 0;
  }

  /** 都晚 ms 毫秒再演：刚歇醒时等显卡提速的那段不算。 */
  hold(ms: number) {
    for (const t of this.tasks) t.start += ms;
  }

  /** 每帧一次；没有要演的立刻返回。来晚了的（页面刚切回来）不补。turn 是镜头绕桌子转了多少。 */
  step(now: number, turn: number) {
    if (!this.tasks.length) return;
    this.turn = turn;
    this.tasks = this.tasks.filter((t) => {
      const k = (now - t.start) / t.ms;
      if (k < 0) return true;
      if (k < 1 && !t.mesh) {
        t.mesh = (this.root.children as NonNullable<Task["mesh"]>[]).find((m) => !m.visible);
        if (t.mesh) Object.assign(t.mesh.material, { map: t.face }), (t.mesh.visible = true);
      }
      if (t.mesh && k < 1) t.mesh.material.opacity = t.step(t.mesh, k);
      else if (t.mesh) t.mesh.visible = false;
      return Boolean(t.mesh) && k < 1;
    });
  }

  /** 这一步不演了（撤销，或者过了两秒）：还在飞的那一枪收掉。落点不归这里管：看结论看得久，收起面板时这一步早过了，正要落。 */
  stop() {
    this.drop((t) => t.key === undefined);
  }

  private drop(gone: (t: Task) => boolean) {
    for (const t of this.tasks) if (t.mesh && gone(t)) t.mesh.visible = false;
    this.tasks = this.tasks.filter((t) => !gone(t));
  }

  dispose() {
    this.drop(() => true);
    for (const m of this.root.children as NonNullable<Task["mesh"]>[]) m.material.dispose();
    this.shape.dispose();
    for (const t of [...Object.values(this.faces), ...this.ails.values()]) t.dispose();
  }
}
