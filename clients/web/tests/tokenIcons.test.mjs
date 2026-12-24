// 没配图的标记按用途归类、选图标颜色的用例。跑法：cd clients/web && npm test
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

const vite = await createServer({
  configFile: false,
  root: fileURLToPath(new URL("..", import.meta.url)),
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { tokenIconKind, iconInk, TOKEN_ICONS } = await vite.ssrLoadModule("/src/table/tokenIcons.ts");

const def = (id, nameZh, name = id) => ({ id, name, nameZh, image: null });

test("按编号和中文名归类，窄的类先判断", () => {
  assert.equal(tokenIconKind(def("deployment-red", "红部署点")), "deploy");
  assert.equal(tokenIconKind(def("zone-terminal", "部署区同色终端")), "terminal");
  assert.equal(tokenIconKind(def("stairs-green-1", "绿色楼梯")), "passage");
  assert.equal(tokenIconKind(def("shield-generator", "护盾发生器")), "power");
  assert.equal(tokenIconKind(def("shield", "护盾")), "device");
  assert.equal(tokenIconKind(def("weapon-prototype", "武器原型")), "weapon");
  assert.equal(tokenIconKind(def("neutral-blue", "蓝色中立任务标记")), "mission");
  assert.equal(tokenIconKind(def("wanted-exit", "出口", "Exit")), "evac");
  assert.equal(tokenIconKind(def("captive", "昏迷的俘虏")), "person");
});

test("配了图的、门、记疲劳的和认不出的不画图标", () => {
  assert.equal(tokenIconKind({ ...def("crate", "物资箱"), image: "assets/crate.png" }), null);
  assert.equal(tokenIconKind(def("door", "门")), null);
  assert.equal(tokenIconKind(def("gas-canisters-strain", "疲劳标记", "Strain Token")), null);
  assert.equal(tokenIconKind(def("mystery", "某物")), null);
  assert.equal(tokenIconKind(undefined), null);
});

test("每一类都有路径；亮底用深色，暗底用浅色", () => {
  for (const d of Object.values(TOKEN_ICONS)) assert.match(d, /^M/);
  assert.match(iconInk("#f0cd4e"), /^rgba\(10,/);
  assert.match(iconInk("#27282a"), /^rgba\(255,/);
  assert.match(iconInk("red"), /^rgba\(255,/);
});
