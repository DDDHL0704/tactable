import { useEffect, useRef, useState } from "react";
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { OBJLoader } from "three/examples/jsm/loaders/OBJLoader.js";
import { assetUrl } from "../api/rest";
import type { Figure, MapDef, MapImage, ReachCell, Seat, Token, TokenDef, UnitDef } from "../api/types";
import { edgeSegment, isVoid, type MapViewProps } from "./MapView";

/*
 * 3D 桌面样机：地块图平铺成桌面，单位、终端、箱子用 3D 模型立在上面。
 * 坐标：一格 = 1 个世界单位，格子 (x, y) 占 X∈[x, x+1]、Z∈[y, y+1]，Y 朝上。
 * 操作：左键拖空白处平移，右键拖旋转，滚轮缩放；左键点棋子选中，按住拖到别的格子就是移动。
 * 模型清单 /_proto3d/manifest.json 是本机样机素材（不进 git），以后换成内容包里的模型字段。
 */

type ModelRef = { obj: string; tex: string | null };
type Manifest = { units: Record<string, ModelRef>; tokens: Record<string, ModelRef> };
type Pick = { kind: "figure" | "token"; id: string };

const SEAT_COLOR: Record<Seat, number> = { p1: 0xe3625b, p2: 0x5b95ec };
const ACCENT = 0xd8b169;
const PROTO = "/_proto3d/";

// ---------- 贴图和模型缓存（跨挂载复用，切回 2D 再切回来不用重下） ----------

const texLoader = new THREE.TextureLoader();
const texCache = new Map<string, THREE.Texture>();
function texture(url: string) {
  let t = texCache.get(url);
  if (!t) {
    t = texLoader.load(url);
    t.colorSpace = THREE.SRGBColorSpace;
    t.anisotropy = 8;
    texCache.set(url, t);
  }
  return t;
}

/**
 * 扫描的模型自带一块圆底座，和我们的本方颜色底座叠在同一高度会互相闪烁。
 * 底座的顶面和侧面是几圈同高的顶点：在模型最低一成高度里找最高的那一圈当底座厚度，
 * 摆放时把模型往下沉这么多（再多沉一点盖住中间微微隆起的地方），让我们的底座把它盖住。
 * 返回厚度占模型总高的比例，找不到这样的圈返回 0。
 */
function baseThickness(obj: THREE.Object3D) {
  const ys: number[] = [];
  obj.traverse((o) => {
    const m = o as THREE.Mesh;
    if (!m.isMesh) return;
    const pos = m.geometry.getAttribute("position");
    for (let i = 0; i < pos.count; i++) ys.push(pos.getY(i));
  });
  let minY = Infinity;
  let maxY = -Infinity;
  for (const y of ys) {
    if (y < minY) minY = y;
    if (y > maxY) maxY = y;
  }
  const h = maxY - minY;
  if (!(h > 0)) return 0;
  const counts = new Map<number, number>();
  for (const y of ys) {
    const k = Math.round(((y - minY) / h) * 1000);
    if (k <= 100) counts.set(k, (counts.get(k) ?? 0) + 1);
  }
  let cut = 0;
  for (const [k, n] of counts) if (n >= 20 && k > cut) cut = k;
  return cut === 0 ? 0 : cut / 1000 + 0.015;
}

const modelCache = new Map<string, Promise<THREE.Group>>();
/** 读 OBJ，套上贴图，底面贴地、水平居中；返回的组只用来 clone。 */
function loadModel(ref: ModelRef): Promise<THREE.Group> {
  let p = modelCache.get(ref.obj);
  if (!p) {
    p = new OBJLoader().loadAsync(PROTO + ref.obj).then((obj) => {
      const mat = new THREE.MeshStandardMaterial({ map: ref.tex ? texture(PROTO + ref.tex) : null, roughness: 0.72, metalness: 0.05 });
      obj.traverse((o) => {
        const m = o as THREE.Mesh;
        if (!m.isMesh) return;
        m.material = mat;
        m.castShadow = true;
        m.receiveShadow = true;
      });
      const sink = baseThickness(obj);
      // 原模组跑在 Unity 里，导入 OBJ 时 X 轴是翻过来的；照样翻一下，模型上的字和图标才是正的。
      obj.scale.x = -1;
      obj.updateMatrixWorld(true);
      const box = new THREE.Box3().setFromObject(obj);
      const c = box.getCenter(new THREE.Vector3());
      obj.position.set(-c.x, -box.min.y, -c.z);
      const wrap = new THREE.Group();
      wrap.add(obj);
      wrap.userData.size = box.getSize(new THREE.Vector3());
      wrap.userData.sink = sink * wrap.userData.size.y;
      return wrap;
    });
    modelCache.set(ref.obj, p);
  }
  return p;
}

/** 把模型缩放进 w×h 格：小单位按底座约 0.9 格、身高不超过 1.15 格；大单位按占地铺满，长边对齐。 */
function fitModel(model: THREE.Group, w: number, h: number) {
  const s = model.userData.size as THREE.Vector3;
  if (w === 1 && h === 1) {
    model.scale.setScalar(Math.min(0.9 / Math.max(s.x, s.z), 1.15 / s.y));
    return;
  }
  const long = Math.max(w, h) * 0.92;
  const short = Math.min(w, h) * 0.92;
  model.scale.setScalar(Math.min(long / Math.max(s.x, s.z), short / Math.min(s.x, s.z)));
  if (w > h !== s.x > s.z) model.rotation.y = Math.PI / 2;
}

/** 没有模型的标记物：画一张带颜色和首字（或图片）的圆片贴图。 */
function tokenFace(color: string, label: string, image: string | null) {
  if (image) return texture(image);
  const c = document.createElement("canvas");
  c.width = c.height = 128;
  const g = c.getContext("2d")!;
  g.fillStyle = color;
  g.fillRect(0, 0, 128, 128);
  g.fillStyle = "rgba(0,0,0,0.75)";
  g.font = "bold 64px -apple-system, sans-serif";
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(label.slice(0, 1), 64, 68);
  const t = new THREE.CanvasTexture(c);
  t.colorSpace = THREE.SRGBColorSpace;
  return t;
}

/** 头顶的生命值小牌，永远朝向镜头。 */
function hpSprite(hp: number, max: number) {
  const c = document.createElement("canvas");
  c.width = 96;
  c.height = 64;
  const g = c.getContext("2d")!;
  g.fillStyle = "rgba(10,14,19,0.82)";
  g.beginPath();
  g.roundRect(4, 8, 88, 48, 24);
  g.fill();
  const ratio = max > 0 ? hp / max : 1;
  g.fillStyle = ratio > 0.6 ? "#5fc98b" : ratio > 0.3 ? "#e8b14a" : "#e0574f";
  g.font = "bold 38px 'DIN Alternate', -apple-system, sans-serif";
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(String(hp), 48, 34);
  const t = new THREE.CanvasTexture(c);
  t.colorSpace = THREE.SRGBColorSpace;
  const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: t, depthTest: false }));
  s.scale.set(0.27, 0.18, 1);
  s.renderOrder = 10;
  return s;
}

function flatSquare(x: number, y: number, w: number, h: number, color: number, opacity: number, lift: number) {
  const m = new THREE.Mesh(new THREE.PlaneGeometry(w, h), new THREE.MeshBasicMaterial({ color, transparent: true, opacity, depthWrite: false }));
  m.rotation.x = -Math.PI / 2;
  m.position.set(x + w / 2, lift, y + h / 2);
  return m;
}

// ---------- 场景 ----------

type Latest = { current: MapViewProps };

class Board3D {
  private renderer: THREE.WebGLRenderer;
  private scene = new THREE.Scene();
  private camera = new THREE.PerspectiveCamera(32, 1, 0.1, 400);
  private controls: OrbitControls;
  private sun = new THREE.DirectionalLight(0xfff3e0, 1.25);
  private mapLayer = new THREE.Group();
  private pieceLayer = new THREE.Group();
  private markLayer = new THREE.Group();
  private pieces = new Map<string, THREE.Group>();
  private pieceKeys = new Map<string, string>();
  private ghost: THREE.Mesh;
  private ray = new THREE.Raycaster();
  private ground = new THREE.Plane(new THREE.Vector3(0, 1, 0), 0);
  private ro: ResizeObserver;
  private down: { x: number; y: number; pick: Pick | null; moved: boolean; cell: [number, number] | null } | null = null;
  private mapKey = "";

  constructor(
    private box: HTMLDivElement,
    private latest: Latest,
  ) {
    this.renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    this.renderer.shadowMap.enabled = true;
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    box.appendChild(this.renderer.domElement);

    this.scene.add(new THREE.HemisphereLight(0xdfe8ff, 0x2a2622, 0.55));
    this.sun.castShadow = true;
    this.sun.shadow.mapSize.set(2048, 2048);
    this.sun.shadow.bias = -0.0004;
    this.sun.shadow.normalBias = 0.02;
    this.scene.add(this.sun, this.sun.target, this.mapLayer, this.pieceLayer, this.markLayer);

    this.ghost = flatSquare(0, 0, 1, 1, ACCENT, 0.4, 0.06);
    this.ghost.visible = false;
    this.scene.add(this.ghost);

    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.screenSpacePanning = false;
    this.controls.mouseButtons = { LEFT: THREE.MOUSE.PAN, MIDDLE: THREE.MOUSE.DOLLY, RIGHT: THREE.MOUSE.ROTATE };
    this.controls.maxPolarAngle = 1.25;
    this.controls.zoomToCursor = true;
    this.controls.minDistance = 3;
    this.controls.maxDistance = 70;

    // 捕获阶段先于 OrbitControls 拿到按下事件：点在棋子上就暂停镜头，改成拖棋子。
    box.addEventListener("pointerdown", this.onDown, { capture: true });
    box.addEventListener("pointermove", this.onMove);
    box.addEventListener("pointerup", this.onUp);
    box.addEventListener("contextmenu", (e) => e.preventDefault());

    this.ro = new ResizeObserver(() => this.resize());
    this.ro.observe(box);
    this.resize();
    this.renderer.setAnimationLoop(() => {
      this.controls.update();
      this.renderer.render(this.scene, this.camera);
    });
  }

  dispose() {
    this.renderer.setAnimationLoop(null);
    this.ro.disconnect();
    this.controls.dispose();
    this.box.removeEventListener("pointerdown", this.onDown, { capture: true });
    this.box.removeEventListener("pointermove", this.onMove);
    this.box.removeEventListener("pointerup", this.onUp);
    this.renderer.dispose();
    this.renderer.domElement.remove();
  }

  private resize() {
    const { width, height } = this.box.getBoundingClientRect();
    if (width === 0 || height === 0) return;
    this.renderer.setSize(width, height, false);
    this.camera.aspect = width / height;
    this.camera.updateProjectionMatrix();
  }

  // ---- 地图 ----

  setMap(map: MapDef, key: string) {
    const first = !this.mapKey.startsWith(map.id + ":");
    if (key === this.mapKey) return;
    this.mapKey = key;
    this.mapLayer.clear();
    const art = map.background || map.images?.length;
    if (art) {
      if (map.background) this.mapLayer.add(...this.tile({ ...map.background, rotation: 0 }));
      map.images?.forEach((img) => this.mapLayer.add(...this.tile(img)));
    } else {
      this.mapLayer.add(this.terrain(map));
    }
    this.mapLayer.add(this.grid(map));
    this.mapLayer.add(this.doors(map));

    if (first) {
      // 光照和阴影范围跟着地图走；镜头从下方斜着看过去。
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
      this.controls.target.set(cx, 0, cz);
      this.fitCamera(map);
    }
  }

  /** 镜头从南边斜 50° 看过去，距离按视角算到整张图刚好放下，再留一成边。 */
  private fitCamera(map: MapDef) {
    const tilt = 0.87;
    const vHalf = THREE.MathUtils.degToRad(this.camera.fov / 2);
    const hHalf = Math.atan(Math.tan(vHalf) * this.camera.aspect);
    const dw = map.width / 2 / Math.tan(hHalf);
    const dh = ((map.height / 2) * Math.cos(tilt)) / Math.tan(vHalf) + (map.height / 2) * Math.sin(tilt);
    const d = Math.max(dw, dh) * 1.06;
    this.camera.position.set(map.width / 2, Math.cos(tilt) * d, map.height / 2 + Math.sin(tilt) * d);
    this.controls.update();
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
    return [place(edge, 0.05, 0.002, 0.09), place(body, 0, 0.03, 0)];
  }

  /** 没有板块贴图的地图（演示包）：按地形字符铺色块。 */
  private terrain(map: MapDef) {
    const g = new THREE.Group();
    const colors: Record<string, number> = { ".": 0x3a4350, "~": 0x4b4632, "#": 0x23272e, x: 0x15171b };
    map.terrain.forEach((row, y) =>
      [...row].forEach((ch, x) => {
        if (ch === "_") return;
        const m = new THREE.Mesh(new THREE.BoxGeometry(0.98, 0.06, 0.98), new THREE.MeshStandardMaterial({ color: colors[ch] ?? 0x3a4350, roughness: 0.9 }));
        m.position.set(x + 0.5, 0, y + 0.5);
        m.receiveShadow = true;
        g.add(m);
      }),
    );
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

  /** 关着的门立成一道矮门板，开着的不画（板块图上本来就有门框）。 */
  private doors(map: MapDef) {
    const g = new THREE.Group();
    for (const e of map.edges) {
      if (e.kind !== "door" || e.open) continue;
      const s = edgeSegment(e.id);
      if (!s) continue;
      const [x1, y1, x2, y2] = s;
      const horizontal = y1 === y2;
      const m = new THREE.Mesh(
        new THREE.BoxGeometry(horizontal ? 0.94 : 0.07, 0.5, horizontal ? 0.07 : 0.94),
        new THREE.MeshStandardMaterial({ color: 0x8a96a3, roughness: 0.35, metalness: 0.6 }),
      );
      m.position.set((x1 + x2) / 2, 0.28, (y1 + y2) / 2);
      m.castShadow = true;
      g.add(m);
    }
    return g;
  }

  // ---- 棋子和标记物 ----

  setPieces(figures: Figure[], tokens: Token[], units: Map<string, UnitDef>, tokenDefs: Map<string, TokenDef>, activated: Set<string>, manifest: Manifest) {
    const alive = new Set<string>();
    for (const f of figures) {
      if (f.x === null || f.y === null) continue;
      const unit = units.get(f.unitDefId);
      const hp = Math.max(0, (unit?.health ?? 0) - f.damage);
      // 外观相关的字段变了才重建，只是挪位置就直接改坐标。
      const key = [f.w, f.h, f.owner, f.defeated, activated.has(f.groupId), hp, f.unitDefId].join("|");
      alive.add(f.id);
      let g = this.pieces.get(f.id);
      if (!g || this.pieceKeys.get(f.id) !== key) {
        if (g) this.pieceLayer.remove(g);
        g = this.figure(f, unit, hp, activated.has(f.groupId), manifest.units[f.unitDefId]);
        this.pieces.set(f.id, g);
        this.pieceKeys.set(f.id, key);
        this.pieceLayer.add(g);
      }
      if (this.down?.pick?.id !== f.id) g.position.set(f.x + f.w / 2, 0.03, f.y + f.h / 2);
    }
    for (const t of tokens) {
      const def = t.defId ? tokenDefs.get(t.defId) : undefined;
      const key = [t.faceUp, t.color, t.label, t.defId].join("|");
      alive.add(t.id);
      let g = this.pieces.get(t.id);
      if (!g || this.pieceKeys.get(t.id) !== key) {
        if (g) this.pieceLayer.remove(g);
        g = this.token(t, def, t.defId ? manifest.tokens[t.defId] : undefined);
        this.pieces.set(t.id, g);
        this.pieceKeys.set(t.id, key);
        this.pieceLayer.add(g);
      }
      if (this.down?.pick?.id !== t.id) g.position.set(t.x + 0.5, 0.03, t.y + 0.5);
    }
    for (const [id, g] of this.pieces)
      if (!alive.has(id)) {
        this.pieceLayer.remove(g);
        this.pieces.delete(id);
        this.pieceKeys.delete(id);
      }
  }

  private figure(f: Figure, unit: UnitDef | undefined, hp: number, activated: boolean, ref: ModelRef | undefined) {
    const g = new THREE.Group();
    g.userData.pick = { kind: "figure", id: f.id } satisfies Pick;
    const seat = new THREE.Color(SEAT_COLOR[f.owner]);
    if (activated) seat.lerp(new THREE.Color(0x3a3f47), 0.65);
    // 底座：本方颜色的圆台，大单位压成椭圆。
    const rim = new THREE.MeshStandardMaterial({ color: seat, roughness: 0.4, metalness: 0.25 });
    const top = new THREE.MeshStandardMaterial({ color: 0x1b2028, roughness: 0.8, map: ref ? null : unit?.image ? texture(assetUrl(unit.image)) : null });
    const base = new THREE.Mesh(new THREE.CylinderGeometry(1, 1.03, 0.06, 48), [rim, top, rim]);
    base.scale.set(f.w * 0.46, 1, f.h * 0.46);
    base.position.y = 0.03;
    base.castShadow = true;
    g.add(base);
    const ring = new THREE.Mesh(new THREE.RingGeometry(0.88, 1, 48), new THREE.MeshBasicMaterial({ color: seat }));
    ring.rotation.x = -Math.PI / 2;
    ring.scale.set(f.w * 0.46, f.h * 0.46, 1);
    ring.position.y = 0.062;
    g.add(ring);
    const body = new THREE.Group();
    body.position.y = 0.06;
    g.add(body);
    if (ref)
      void loadModel(ref).then((proto) => {
        const m = proto.clone();
        fitModel(m, f.w, f.h);
        m.position.y = -(m.userData.sink as number) * m.scale.y;
        body.add(m);
        const top = new THREE.Box3().setFromObject(m).max.y;
        if (unit && unit.health > 0 && !f.defeated) {
          const s = hpSprite(hp, unit.health);
          s.position.y = top + 0.22;
          body.add(s);
        }
      });
    else if (unit && unit.health > 0 && !f.defeated) {
      const s = hpSprite(hp, unit.health);
      s.position.y = 0.3;
      body.add(s);
    }
    // 被击败的放倒在格子里，一眼能看出来又不挡路。
    if (f.defeated) {
      body.rotation.z = Math.PI / 2;
      body.position.set(0.25, 0.2, 0);
      base.visible = false;
    }
    return g;
  }

  private token(t: Token, def: TokenDef | undefined, ref: ModelRef | undefined) {
    const g = new THREE.Group();
    g.userData.pick = { kind: "token", id: t.id } satisfies Pick;
    if (ref && t.faceUp) {
      void loadModel(ref).then((proto) => {
        const m = proto.clone();
        const s = m.userData.size as THREE.Vector3;
        // 原模组的终端、箱子做得偏大，压到大半格、半格高，不抢棋子的戏。
        m.scale.setScalar(Math.min(0.62 / Math.max(s.x, s.z), 0.5 / s.y));
        g.add(m);
      });
      return g;
    }
    const color = t.color ?? def?.color ?? "#aaaaaa";
    const face = tokenFace(color, t.faceUp ? t.label : "?", t.faceUp && def?.image ? assetUrl(def.image) : null);
    const side = new THREE.MeshStandardMaterial({ color: new THREE.Color(color).multiplyScalar(0.55), roughness: 0.6 });
    const top = new THREE.MeshStandardMaterial({ map: face, roughness: 0.6 });
    const m = new THREE.Mesh(new THREE.CylinderGeometry(0.33, 0.33, 0.07, 6), [side, top, side]);
    // 圆柱顶面的贴图默认朝右，转 90° 让字和图朝上（朝地图北边）。
    m.rotation.y = Math.PI / 2;
    m.position.y = 0.035;
    m.castShadow = true;
    g.add(m);
    return g;
  }

  // ---- 选中、移动范围、视线、部署区 ----

  setMarks(selectedId: string | null, reach: ReachCell[] | null, los: [number, number, number, number][] | null, zones: { seat: Seat; cells: [number, number][] }[], figures: Figure[]) {
    this.markLayer.clear();
    for (const z of zones) for (const [x, y] of z.cells) this.markLayer.add(flatSquare(x, y, 1, 1, SEAT_COLOR[z.seat], 0.2, 0.045));
    for (const c of reach ?? []) this.markLayer.add(flatSquare(c.x + 0.06, c.y + 0.06, 0.88, 0.88, c.canEnd ? 0x5fc98b : 0xe8b14a, 0.28, 0.05));
    for (const [x1, y1, x2, y2] of los ?? []) {
      const geo = new THREE.BufferGeometry().setFromPoints([new THREE.Vector3(x1, 0.45, y1), new THREE.Vector3(x2, 0.45, y2)]);
      this.markLayer.add(new THREE.Line(geo, new THREE.LineBasicMaterial({ color: 0xffe08a })));
    }
    const sel = figures.find((f) => f.id === selectedId && f.x !== null);
    if (sel) {
      const r = Math.min(sel.w, sel.h) * 0.5;
      const ring = new THREE.Mesh(new THREE.RingGeometry(r * 0.98, r * 1.12, 48), new THREE.MeshBasicMaterial({ color: ACCENT, transparent: true, opacity: 0.95, depthWrite: false }));
      ring.rotation.x = -Math.PI / 2;
      ring.scale.set(sel.w / Math.min(sel.w, sel.h), sel.h / Math.min(sel.w, sel.h), 1);
      ring.position.set(sel.x! + sel.w / 2, 0.06, sel.y! + sel.h / 2);
      this.markLayer.add(ring);
    }
  }

  // ---- 指针 ----

  private ndc(e: { clientX: number; clientY: number }) {
    const r = this.box.getBoundingClientRect();
    return new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
  }

  private pick(e: PointerEvent): Pick | null {
    this.ray.setFromCamera(this.ndc(e), this.camera);
    const hit = this.ray.intersectObjects(this.pieceLayer.children, true).find((h) => !(h.object as THREE.Sprite).isSprite);
    for (let o: THREE.Object3D | null = hit?.object ?? null; o; o = o.parent) if (o.userData.pick) return o.userData.pick as Pick;
    return null;
  }

  /** 屏幕坐标落在哪一格；不在地图上返回 null。 */
  cellAt(e: { clientX: number; clientY: number }): [number, number] | null {
    this.ray.setFromCamera(this.ndc(e), this.camera);
    const p = this.ray.ray.intersectPlane(this.ground, new THREE.Vector3());
    const map = this.latest.current.map;
    if (!p) return null;
    const x = Math.floor(p.x);
    const y = Math.floor(p.z);
    if (x < 0 || y < 0 || x >= map.width || y >= map.height) return null;
    return [x, y];
  }

  showGhost(cell: [number, number] | null, w = 1, h = 1) {
    this.ghost.visible = cell !== null;
    if (!cell) return;
    this.ghost.scale.set(w, h, 1);
    this.ghost.position.set(cell[0] + w / 2, 0.06, cell[1] + h / 2);
  }

  private onDown = (e: PointerEvent) => {
    if (e.button !== 0) return;
    const pick = this.pick(e);
    this.down = { x: e.clientX, y: e.clientY, pick, moved: false, cell: null };
    if (pick) {
      this.controls.enabled = false;
      this.box.setPointerCapture(e.pointerId);
    }
  };

  private onMove = (e: PointerEvent) => {
    const d = this.down;
    if (!d) return;
    if (!d.moved && Math.hypot(e.clientX - d.x, e.clientY - d.y) < 4) return;
    d.moved = true;
    if (!d.pick) return;
    d.cell = this.cellAt(e);
    const f = this.latest.current.figures.find((x) => x.id === d.pick!.id);
    const w = f?.w ?? 1;
    const h = f?.h ?? 1;
    this.showGhost(d.cell, w, h);
    const g = this.pieces.get(d.pick.id);
    if (g && d.cell) g.position.set(d.cell[0] + w / 2, 0.25, d.cell[1] + h / 2);
  };

  private onUp = (e: PointerEvent) => {
    const d = this.down;
    this.down = null;
    this.controls.enabled = true;
    this.showGhost(null);
    if (!d) return;
    const p = this.latest.current;
    const mods = { altKey: e.altKey, shiftKey: e.shiftKey };
    if (!d.pick) {
      if (d.moved) return;
      const cell = this.cellAt(e);
      if (cell) p.onCellClick(cell[0], cell[1], mods);
      else p.onSelectFigure(null, mods);
      return;
    }
    if (!d.moved) {
      if (d.pick.kind === "figure") p.onSelectFigure(d.pick.id, mods);
      return;
    }
    if (d.cell) {
      if (d.pick.kind === "figure") p.onFigureDrop(d.pick.id, d.cell[0], d.cell[1]);
      else p.onTokenDrop(d.pick.id, d.cell[0], d.cell[1]);
    }
    // 服务器不接受这一步时位置不会变，过一会儿按最新状态摆回去。
    const id = d.pick.id;
    window.setTimeout(() => {
      const f = this.latest.current.figures.find((x) => x.id === id);
      const t = this.latest.current.tokens.find((x) => x.id === id);
      const g = this.pieces.get(id);
      if (g && f && f.x !== null && f.y !== null) g.position.set(f.x + f.w / 2, 0.03, f.y + f.h / 2);
      if (g && t) g.position.set(t.x + 0.5, 0.03, t.y + 0.5);
    }, 1200);
  };
}

// ---------- React 外壳 ----------

export function MapView3D(props: MapViewProps) {
  const boxRef = useRef<HTMLDivElement>(null);
  const boardRef = useRef<Board3D | null>(null);
  const latest = useRef(props);
  latest.current = props;
  const [manifest, setManifest] = useState<Manifest | null>(null);
  const [ready, setReady] = useState(false);

  useEffect(() => {
    const empty: Manifest = { units: {}, tokens: {} };
    fetch(PROTO + "manifest.json")
      .then((r) => (r.ok ? r.json() : empty))
      .then(setManifest, () => setManifest(empty));
  }, []);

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
  // 服务器每次推状态都是新对象；只有换图或开关门时才重建地图层。
  const mapKey = `${map.id}:${map.edges
    .filter((e) => e.open)
    .map((e) => e.id)
    .join(",")}`;
  useEffect(() => {
    if (ready) boardRef.current?.setMap(latest.current.map, mapKey);
  }, [ready, mapKey]);

  useEffect(() => {
    if (ready && manifest) boardRef.current?.setPieces(props.figures, props.tokens, props.units, props.tokenDefs, props.groupsActivated, manifest);
  }, [ready, manifest, props.figures, props.tokens, props.units, props.tokenDefs, props.groupsActivated]);

  useEffect(() => {
    if (ready) boardRef.current?.setMarks(props.selectedId, props.reach, props.losLines, props.deployZones, props.figures);
  }, [ready, props.selectedId, props.reach, props.losLines, props.deployZones, props.figures]);

  return (
    <div
      className="map map-3d"
      ref={boxRef}
      // 从侧栏备战区把棋子拖进地图（HTML 拖放）。
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes("text/x-figure")) return;
        e.preventDefault();
        boardRef.current?.showGhost(boardRef.current.cellAt(e));
      }}
      onDragLeave={() => boardRef.current?.showGhost(null)}
      onDrop={(e) => {
        const id = e.dataTransfer.getData("text/x-figure");
        boardRef.current?.showGhost(null);
        if (!id) return;
        e.preventDefault();
        const cell = boardRef.current?.cellAt(e);
        if (cell) props.onFigureDrop(id, cell[0], cell[1]);
      }}
    />
  );
}
