import { useRef, useState } from "react";
import type { Ping } from "./MapView";
import { Table, type TableActions } from "./Table";
import { attackMeasure, attackPackage, attackPreview, attackView, rollInstead, spendAction, type AttackScene } from "./attackFixture";
import { applyFixtureOp, fixtureCampaignView, fixtureInsertedView, fixturePackage, fixtureView } from "./fixture";
import { missionPackage, missionPurse, missionView } from "./missionFixture";

/**
 * 不连服务器的本地样例，只用来调界面。移动范围和测量没有几何库，返回空结果。
 * 默认坐红方；#/fixture/p2 坐蓝方，看英雄方才有的操作（比如领补给箱）。
 * #/fixture/campaign 是战役版（分激活和状态阶段、英雄疲劳），同样可以加 /p2。
 * #/fixture/inserted 是插入行动（移动后接着攻击，#323）；加 /p2 看另一方只剩“等红方选择”。
 * #/fixture/attack 是攻击确认，加 /p2 是英雄方打人；/dice 自己挑骰子，/confirm 效果引出的攻击，/old 服务器没有攻击预览。
 * #/fixture/mission 是有剧本的任务：四名英雄带牌，看常驻状态和指挥官方的剧本。
 */
export function FixtureTable() {
  const scene = /^#\/fixture\/attack(?:\/(dice|confirm|old))?/.exec(location.hash);
  const mission = location.hash.startsWith("#/fixture/mission");
  const [view, setView] = useState(() => {
    const hash = location.hash;
    if (scene) return attackView((scene[1] ?? "attack") as AttackScene, hash.endsWith("/p2") ? "p2" : "p1");
    if (mission) return missionView(hash.endsWith("/p2") ? "p2" : "p1");
    const base = hash.startsWith("#/fixture/campaign") ? fixtureCampaignView : hash.startsWith("#/fixture/inserted") ? fixtureInsertedView : fixtureView;
    return location.hash.endsWith("/p2") ? { ...base, you: "p2" as const } : base;
  });
  const [pings, setPings] = useState<Ping[]>([]);
  // 连着发的操作（比如攻击后自动扣行动）要接在上一步的结果上，不能用渲染时的旧桌面。
  const latest = useRef(view);
  latest.current = view;
  const actions: TableActions = {
    do: async (raw) => {
      const declared = raw.type === "attack.declare";
      const op = declared ? rollInstead(latest.current, raw as unknown as Parameters<typeof rollInstead>[1]) : raw;
      const r = applyFixtureOp(latest.current, op);
      latest.current = declared ? spendAction(r.view) : r.view;
      setView(latest.current);
      return r.result;
    },
    takeSeat: async () => ({ ok: true }),
    queryReach: async () => ({ cells: [] }),
    queryMeasure: async (from, to) => (scene ? attackMeasure(latest.current, from, to) : { distance: null, adjacent: false, los: false, losLines: null }),
    queryCommandPlays: async () => ({ viewOrder: 0, canSubmit: false, cards: [] }),
    queryAttackPreview: async (request) => (scene && scene[1] !== "old" ? attackPreview(latest.current, request) : null),
    ping: (x, y) => {
      const id = Date.now();
      setPings((list) => [...list, { id, x, y, seat: view.you }]);
      setTimeout(() => setPings((list) => list.filter((p) => p.id !== id)), 2200);
    },
    chat: (text) => setView((v) => ({ ...v, chat: [...v.chat, { at: new Date().toISOString(), seat: v.you, nickname: "我", text }] })),
  };
  // 和服务器一样，待选的选项只发给选择方；另一方只知道有几项。
  const choice = view.action?.choice;
  const shown = view.action && choice && view.action.waitingFor !== view.you ? { ...view, action: { ...view.action, choice: { optionCount: choice.optionCount } } } : view;
  return <Table view={shown} pkg={scene ? attackPackage : mission ? missionPackage : fixturePackage} actions={actions} connection="online" pings={pings} purse={mission ? missionPurse : null} />;
}
