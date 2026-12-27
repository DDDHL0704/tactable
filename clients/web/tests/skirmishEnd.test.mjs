// 遭遇战结局卡：击败了对方几组、几点。写法同 cardRow.test.mjs。
import { after, test } from "node:test";
import assert from "node:assert/strict";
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
  optimizeDeps: { noDiscovery: true, include: [] },
});
after(() => vite.close());
const { SkirmishEnd } = await vite.ssrLoadModule("/src/table/SkirmishEnd.tsx");

const group = (id, owner, figureIds, more = {}) => ({ id, owner, unitDefId: "u-foot", label: "步兵", activated: false, figureIds, ...more });
const figure = (id, defeated) => ({ id, defeated });
const seat = (label) => ({ label, playerId: null, nickname: null, connected: true });
const view = (more = {}) => ({
  roomId: "r1", mode: "skirmish", you: "p1", round: 4, log: [], trackers: [],
  seats: { p1: seat("红方"), p2: seat("蓝方") },
  groups: [
    group("g1", "p2", ["f1", "f2"]),
    group("g2", "p2", ["f3", "f4"]),
    group("g3", "p2", ["f5"], { seatCompanion: true }),
    group("g4", "p2", ["f6"], { companionOfFigureId: "f1" }),
    group("g5", "neutral", ["f7"]),
    group("g6", "p1", ["f8"]),
  ],
  figures: [figure("f1", true), figure("f2", true), figure("f3", true), figure("f4", false), figure("f5", true), figure("f6", true), figure("f7", true), figure("f8", false)],
  skirmishResult: { winner: "p1", reason: "points" },
  ...more,
});
const beaten = (v) => [...renderToStaticMarkup(createElement(SkirmishEnd, { view: v, goal: 40, onClose() {} })).matchAll(/class="end-beat">([^<]*)</g)].map((m) => m[1]);

test("只数对方全灭的部署组，同伴和中立的不算；服务器没给击败费用就只写组数", () => {
  assert.deepEqual(beaten(view()), ["击败 1 组", "\u00a0"]);
});

test("点数照服务器累计的击败费用写", () => {
  const skirmishResult = { winner: "p1", reason: "points", defeatedCosts: { p1: 6, p2: 0 } };
  assert.deepEqual(beaten(view({ skirmishResult })), ["击败 1 组 · 6 点", "\u00a0"]);
});
