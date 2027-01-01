import { useEffect, useRef, useState } from "react";
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { cloneModel, loadModel, placeModel, placeTokenModel } from "../table/model3d";

/**
 * 编辑器里的模型预览：按桌面上同样的规则摆好（单位站在本方颜色底座上），慢慢转。
 * 可以拖着转、滚轮缩放。three.js 体积大，这个组件按需加载，没模型的条目不会下载它。
 */
export default function ModelPreview(p: { assetId: string; w: number; h: number; token?: boolean; color: string }) {
  const box = useRef<HTMLDivElement>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const el = box.current!;
    let alive = true;
    setFailed(false);
    let renderer: THREE.WebGLRenderer;
    try {
      renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
    } catch {
      // 浏览器不支持 WebGL：桌面会退回 2D，这里也只提示，不影响保存。
      setFailed(true);
      return;
    }
    renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
    el.prepend(renderer.domElement);

    const scene = new THREE.Scene();
    scene.add(new THREE.HemisphereLight(0xdfe6ef, 0x20242b, 1.6));
    const sun = new THREE.DirectionalLight(0xffffff, 2.2);
    sun.position.set(2, 4, 3);
    scene.add(sun);
    const camera = new THREE.PerspectiveCamera(30, 1, 0.05, 100);
    const controls = new OrbitControls(camera, renderer.domElement);
    controls.autoRotate = true;
    controls.autoRotateSpeed = 2.5;
    controls.enablePan = false;
    controls.enableDamping = true;

    const span = Math.max(p.w, p.h);
    const disposables: { dispose(): void }[] = [];
    if (!p.token) {
      const geo = new THREE.CylinderGeometry(1, 1.03, 0.06, 48);
      const mat = new THREE.MeshStandardMaterial({ color: p.color, roughness: 0.4, metalness: 0.25 });
      const base = new THREE.Mesh(geo, mat);
      base.scale.set(p.w * 0.46, 1, p.h * 0.46);
      base.position.y = 0.03;
      scene.add(base);
      disposables.push(geo, mat);
    }
    const body = new THREE.Group();
    body.position.y = p.token ? 0 : 0.06;
    scene.add(body);

    // 镜头从斜上方看向模型中部，距离按占格和模型高度算到刚好放下。
    const fit = (height: number) => {
      const r = Math.max(span * 0.68, height * 0.62, 0.35);
      controls.target.set(0, height * 0.45, 0);
      camera.position.copy(controls.target).add(new THREE.Vector3(0, 0.42, 0.91).multiplyScalar(r / Math.tan(THREE.MathUtils.degToRad(15))));
      controls.update();
    };
    fit(1);

    const resize = () => {
      const { width, height } = el.getBoundingClientRect();
      if (!width || !height) return;
      renderer.setSize(width, height, false);
      camera.aspect = width / height;
      camera.updateProjectionMatrix();
    };
    const ro = new ResizeObserver(resize);
    ro.observe(el);
    resize();

    const own = new Map<THREE.Material, THREE.Material>();
    void loadModel(p.assetId).then((proto) => {
      if (!alive) return;
      if (!proto) return setFailed(true);
      const m = cloneModel(proto, own);
      if (p.token) placeTokenModel(m);
      else placeModel(m, p.w, p.h);
      body.add(m);
      fit((m.userData.size as THREE.Vector3).y * m.scale.y);
    });

    renderer.setAnimationLoop(() => {
      controls.update();
      renderer.render(scene, camera);
    });
    return () => {
      alive = false;
      renderer.setAnimationLoop(null);
      ro.disconnect();
      controls.dispose();
      for (const d of [...disposables, ...own.values()]) d.dispose();
      renderer.dispose();
      renderer.domElement.remove();
    };
  }, [p.assetId, p.w, p.h, p.token, p.color]);

  return <div className="ed-model-view" ref={box}>{failed && <span>读不了这个模型，换一个 .glb 试试</span>}</div>;
}
