// 开箱：从战报里认出刚开的那一箱，牌面写清去了哪；亮出来的部署牌一并排开。
// 跑法：cd clients/web && npm test
import { after, test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";

const vite = await createServer({
  configFile: false,
  root: fileURLToPath(new URL("..", import.meta.url)),
  logLevel: "error",
  appType: "custom",
  server: { middlewareMode: true, ws: false },
  // 只转用到的文件，不用扫依赖做预打包（扫到一半关服务会报错）。
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { cratesIn, nextCrate } = await vite.ssrLoadModule("/src/table/supply.ts");
const { CrateList, CrateReveal } = await vite.ssrLoadModule("/src/table/CrateReveal.tsx");
const { missionPackage: pkg, missionView, openCrate } = await vite.ssrLoadModule("/src/table/missionFixture.ts");

const units = new Map(pkg.units.map((u) => [u.id, u]));
const supply = (more) => ({ kind: "supply", figureId: "mf0", cardId: "c-medkit", used: false, ...more });
const line = (seq, changes, more = {}) => ({ seq, at: "", seat: "p2", text: "", undone: false, changes, ...more });

test("只认没撤掉的箱，按先后", () => {
  const log = [line(3, [supply()]), line(5, [supply({ cardId: "c-flare" })], { undone: true }), line(7, [{ kind: "interact" }]), line(8, [supply({ cardId: "c-intel" })])];
  assert.deepEqual(cratesIn(log).map((c) => c.key), ["3:c-medkit", "8:c-intel"]);
});

test("一步里先抽到、再生效写成两行，并成一次", () => {
  const [one, ...rest] = cratesIn([line(8, [supply()]), line(8, [supply({ used: true, revealed: [] })])]);
  assert.equal(rest.length, 0);
  assert.equal(one.used, true);
  assert.deepEqual(one.revealed, []);
});

test("还要先选的：先只有牌，答完还是同一箱，补上去向；撤销了就没了", () => {
  const open = line(8, [supply({ used: undefined })]);
  const [waiting] = cratesIn([open]);
  assert.equal(waiting.used, undefined);
  assert.equal(nextCrate([open], [], new Set()).key, "8:c-medkit");
  for (const used of [true, false]) {
    const [done] = cratesIn([line(8, [supply({ used, revealed: [] })])]);
    assert.deepEqual([done.key, done.used, done.revealed], [waiting.key, used, []]);
  }
  assert.deepEqual(cratesIn([{ ...open, undone: true }]), []);
  const view = missionView("p2");
  const html = renderToStaticMarkup(createElement(CrateReveal, { crate: { ...waiting, seat: "p2" }, view, pkg, units, seatName: () => "英雄方", onDone() {} }));
  assert.match(html, /开出/);
  assert.doesNotMatch(html, /收进手里|当场用掉/);
});

const show = (you, used) => {
  const view = openCrate(missionView(you), used);
  const crate = cratesIn(view.log)[0];
  return renderToStaticMarkup(createElement(CrateReveal, { crate, view, pkg, units, seatName: (s) => (s === "p1" ? "指挥官方" : "英雄方"), onDone() {} }));
};

test("进了手里和当场用掉写得出区别；两席都是停在边上的一块，不是盖住桌面的弹层", () => {
  assert.match(show("p2", false), /收进手里/);
  assert.match(show("p2", true), /当场用掉/);
  assert.doesNotMatch(show("p2", false), /crate-shown/);
  for (const html of [show("p1", false), show("p2", true)]) {
    assert.doesNotMatch(html, /modal-backdrop/);
    assert.match(html, /data-cover/);
    assert.match(html, /aria-label="收起"/);
  }
  // 停在开箱那枚的对面。
  const { figures, map } = missionView("p2");
  const f = figures.find((x) => x.id === "mf0");
  assert.match(show("p2", false), f.x * 2 + f.w > map.width ? /at-left/ : /at-right/);
});

test("亮出来的部署牌一张张排开，被看到的一方写成你", () => {
  assert.equal(show("p2", true).match(/<li/g).length, 5);
  assert.match(show("p2", true), /指挥官方手里的部署牌/);
  assert.match(show("p1", true), /你手里的部署牌/);
});

test("点物资箱看每一箱开出了什么，结算换多少只写一次", () => {
  const view = missionView("p2");
  const html = renderToStaticMarkup(createElement(CrateList, { opened: view.story.supplyCrates.opened, count: 3, each: 50, view, pkg, units, onClose() {} }));
  assert.equal(html.match(/<li/g).length, 3);
  assert.match(html, /急救包/);
  assert.match(html, /结算时每箱 <b>50<\/b> 信用点/);
});

test("升级前开的箱子没有记录：照实说，不写可能偏少的数；花光了照样能翻", () => {
  const view = missionView("p2");
  const list = (opened, count) => renderToStaticMarkup(createElement(CrateList, { opened, count, each: 50, view, pkg, units, onClose() {} }));
  assert.match(list(view.story.supplyCrates.opened, 5), /更早开的没有记录/);
  assert.match(list(view.story.supplyCrates.opened, 5), /还有 <b>5<\/b> 箱/);
  assert.doesNotMatch(list(view.story.supplyCrates.opened, 3), /crate-lost/);
  assert.match(list([], 3), /更早开的没有记录/);
  assert.match(list(view.story.supplyCrates.opened, 0), /箱子都花掉了/);
});

test("一箱一箱看；断线时错过的一起跳过，不一箱箱补放", () => {
  const log = [line(3, [supply()]), line(5, [supply({ cardId: "c-flare" })]), line(8, [supply({ cardId: "c-intel" })])];
  assert.equal(nextCrate(log, [], new Set()).cardId, "c-medkit");
  assert.equal(nextCrate(log, ["3:c-medkit"], new Set()).cardId, "c-flare");
  assert.equal(nextCrate(log, [], new Set(["3:c-medkit", "5:c-flare"])).cardId, "c-intel");
  assert.equal(nextCrate(log, ["8:c-intel"], new Set(["3:c-medkit", "5:c-flare"])), null);
});

test("牌没露面时整块不接点击，收起键等牌翻完才有", () => {
  const css = readFileSync(new URL("../src/styles.css", import.meta.url), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
  assert.match(css, /@keyframes crate-in \{\s*from \{[^}]*visibility: hidden/);
  assert.match(css, /\.crate-shut \{\s*animation: crate-in/);
});
