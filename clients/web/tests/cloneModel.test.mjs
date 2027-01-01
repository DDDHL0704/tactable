// 模型的材质每张桌面各配一份：收桌时放掉自己的，正开着的预览不受影响。写法同 cornerMark.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";
import * as THREE from "three";

const vite = await createServer({
  configFile: false,
  root: fileURLToPath(new URL("..", import.meta.url)),
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { cloneModel } = await vite.ssrLoadModule("/src/table/model3d.ts");

const skin = new THREE.MeshStandardMaterial({ color: 0x336699, map: new THREE.Texture() });
const proto = new THREE.Group();
proto.add(new THREE.Mesh(new THREE.BoxGeometry(), skin), new THREE.Mesh(new THREE.BoxGeometry(), skin));
proto.userData = { shared: true };
const paint = (m) => m.children.map((o) => o.material);

test("同一张桌面上摆几份都用同一份材质，形状和贴图照旧共用", () => {
  const own = new Map();
  const [a, b] = [cloneModel(proto, own), cloneModel(proto, own)];
  assert.equal(own.size, 1);
  assert.equal(new Set([...paint(a), ...paint(b)]).size, 1);
  assert.equal(a.children[0].geometry, proto.children[0].geometry);
  assert.equal(paint(a)[0].map, skin.map);
  assert.equal(paint(a)[0].color.getHex(), 0x336699);
  assert.equal(a.userData.shared, true);
});

test("收掉一张桌面不碰原件，也不碰另一张", () => {
  const [table, preview] = [new Map(), new Map()];
  cloneModel(proto, table);
  const kept = paint(cloneModel(proto, preview))[0];
  const gone = [];
  for (const [name, m] of [["原件", skin], ["另一张", kept], ["这张", table.get(skin)]]) m.addEventListener("dispose", () => gone.push(name));
  for (const m of table.values()) m.dispose();
  assert.deepEqual(gone, ["这张"]);
  assert.deepEqual(paint(proto), [skin, skin]);
});
