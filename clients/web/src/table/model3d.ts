import * as THREE from "three";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import { MeshoptDecoder } from "three/examples/jsm/libs/meshopt_decoder.module.js";
import { assetUrl } from "../api/rest";

/*
 * 内容包里的 3D 模型（.glb）：读取、对齐、按占格摆放。3D 桌面和编辑器预览共用，两边看到的一样。
 * 模型约定见 docs/CONTRACT.md 第 6 节（1 单位 = 1 格，最低点在 y=0，正面朝 +Z）。
 */

/**
 * 扫描的模型自带一块圆底座，和我们的本方颜色底座叠在同一高度会互相闪烁。
 * 底座的顶面和侧面是几圈同高的顶点：在模型最低一成高度里找最高的那一圈当底座厚度，
 * 摆放时把模型往下沉这么多（再多沉一点盖住中间微微隆起的地方），让我们的底座把它盖住。
 * 顶点按世界坐标算（压缩过的模型顶点带节点缩放）。返回厚度占模型总高的比例，找不到返回 0。
 */
function baseThickness(root: THREE.Object3D) {
  const ys: number[] = [];
  const v = new THREE.Vector3();
  root.traverse((o) => {
    const m = o as THREE.Mesh;
    if (!m.isMesh) return;
    const pos = m.geometry.getAttribute("position");
    for (let i = 0; i < pos.count; i++) ys.push(v.fromBufferAttribute(pos, i).applyMatrix4(m.matrixWorld).y);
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

const gltf = new GLTFLoader().setMeshoptDecoder(MeshoptDecoder);
const modelCache = new Map<string, Promise<THREE.Group | null>>();

/** 读一个 glb 资源：底面贴地、水平居中，记下尺寸和底座厚度。返回的组只用来 clone；读不了返回 null（棋子改用贴图）。 */
export function loadModel(assetId: string): Promise<THREE.Group | null> {
  let p = modelCache.get(assetId);
  if (!p) {
    p = gltf.loadAsync(assetUrl(assetId)).then(
      ({ scene }) => {
        scene.traverse((o) => {
          const m = o as THREE.Mesh;
          if (!m.isMesh) return;
          m.castShadow = true;
          m.receiveShadow = true;
        });
        scene.updateMatrixWorld(true);
        const box = new THREE.Box3().setFromObject(scene);
        const size = box.getSize(new THREE.Vector3());
        const c = box.getCenter(new THREE.Vector3());
        const sink = baseThickness(scene) * size.y;
        // 契约要求模型已经居中贴地；这里再对齐一次，导出时差一点也不会浮空或偏格。
        scene.position.x -= c.x;
        scene.position.y -= box.min.y;
        scene.position.z -= c.z;
        const wrap = new THREE.Group();
        wrap.add(scene);
        wrap.userData = { size, sink, shared: true };
        return wrap;
      },
      (err) => {
        console.warn("模型读取失败", assetId, err);
        return null;
      },
    );
    modelCache.set(assetId, p);
  }
  return p;
}

/**
 * 照原样摆一份：形状和贴图共用，材质换成自己的，记在 own 里，收场时由用的人放掉。
 * three 在材质上记着画过它的渲染器，共用的话，关掉的桌面和预览一直被它拽着，反复进出越积越多；形状和贴图，渲染器收场时自己会断开。
 */
export function cloneModel(proto: THREE.Group, own: Map<THREE.Material, THREE.Material>) {
  const m = proto.clone();
  m.traverse((o) => {
    const mesh = o as THREE.Mesh<THREE.BufferGeometry, THREE.Material>;
    if (!mesh.isMesh) return;
    const made = own.get(mesh.material) ?? mesh.material.clone();
    own.set(mesh.material, made);
    mesh.material = made;
  });
  return m;
}

/**
 * 摆进 w×h 格。模型按契约已是一格一单位，大小合理就原样用（保留高矮比例）；
 * 明显过大或过小（没按约定导出）才缩放进占格：小单位底座约 0.9 格、身高不超过 1.15 格，大单位按占地铺满。
 * 长方形的大单位，模型长边和占格长边对齐。
 */
export function placeModel(m: THREE.Group, w: number, h: number) {
  const s = m.userData.size as THREE.Vector3;
  const foot = Math.max(s.x, s.z);
  let k = 1;
  if (w === 1 && h === 1) {
    if (foot < 0.5 || foot > 1.3 || s.y > 2.2) k = Math.min(0.9 / foot, 1.15 / s.y);
  } else {
    const fit = Math.min((Math.max(w, h) * 0.92) / foot, (Math.min(w, h) * 0.92) / Math.min(s.x, s.z));
    if (fit < 0.7 || fit > 1.4) k = fit;
  }
  m.scale.setScalar(k);
  if (w !== h && w > h !== s.x > s.z) m.rotation.y = Math.PI / 2;
  m.position.y = -(m.userData.sink as number) * k;
}

/** 标记物模型按约定最长水平边约 0.6 格；没按约定的压到大半格、半格高，不抢棋子的戏。 */
export function placeTokenModel(m: THREE.Group) {
  const s = m.userData.size as THREE.Vector3;
  const foot = Math.max(s.x, s.z);
  if (foot < 0.3 || foot > 1 || s.y > 1) m.scale.setScalar(Math.min(0.62 / foot, 0.5 / s.y));
}
