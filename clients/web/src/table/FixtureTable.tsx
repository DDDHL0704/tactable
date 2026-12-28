import { useRef, useState } from "react";
import type { Ping } from "./MapView";
import { Table, type TableActions } from "./Table";
import { applyFixtureOp, fixtureCampaignView, fixtureInsertedView, fixturePackage, fixtureView } from "./fixture";
import { landView, missionPackage, missionPurse, missionView, walkView, withRoute } from "./missionFixture";

/**
 * 不连服务器的本地样例，只用来调界面。移动范围和测量没有几何库，返回空结果。
 * 默认坐红方；#/fixture/p2 坐蓝方，看英雄方才有的操作（比如领补给箱）。
 * #/fixture/campaign 是战役版（分激活和状态阶段、英雄疲劳），同样可以加 /p2。
 * #/fixture/inserted 是插入行动（移动后接着攻击，#323）；加 /p2 看另一方只剩“等红方选择”。
 * #/fixture/mission 是有剧本的任务：四名英雄带牌，看常驻状态和指挥官方的剧本。
 * #/fixture/mission/walk 是其中一名英雄正要移动，看每格的花费和沿路走的动画。
 * #/fixture/mission/land 是指挥官方正要放一架占两格的机枪，看整个底座的预览和换朝向；加 /p2 看另一方写着在等什么。
 */
export function FixtureTable() {
  const mission = location.hash.startsWith("#/fixture/mission");
  const [view, setView] = useState(() => {
    const hash = location.hash;
    if (hash.endsWith("/walk")) return walkView();
    if (hash.includes("/land")) return { ...landView(), you: hash.endsWith("/p2") ? ("p2" as const) : ("p1" as const) };
    if (mission) return missionView(hash.endsWith("/p2") ? "p2" : "p1");
    const base = hash.startsWith("#/fixture/campaign") ? fixtureCampaignView : hash.startsWith("#/fixture/inserted") ? fixtureInsertedView : fixtureView;
    return location.hash.endsWith("/p2") ? { ...base, you: "p2" as const } : base;
  });
  const [pings, setPings] = useState<Ping[]>([]);
  // 连着发的操作（比如攻击后自动扣行动）要接在上一步的结果上，不能用渲染时的旧桌面。
  const latest = useRef(view);
  latest.current = view;
  const actions: TableActions = {
    do: async (op) => {
      const r = applyFixtureOp(latest.current, op);
      const next = mission && r.result.ok ? withRoute(latest.current, r.view, op) : r.view;
      latest.current = next;
      setView(next);
      return r.result;
    },
    takeSeat: async () => ({ ok: true }),
    queryReach: async () => ({ cells: [] }),
    queryMeasure: async () => ({ distance: null, adjacent: false, los: false, losLines: null }),
    queryCommandPlays: async () => ({ viewOrder: 0, canSubmit: false, cards: [] }),
    ping: (x, y) => {
      const id = Date.now();
      setPings((list) => [...list, { id, x, y, seat: view.you }]);
      setTimeout(() => setPings((list) => list.filter((p) => p.id !== id)), 2200);
    },
    chat: (text) => setView((v) => ({ ...v, chat: [...v.chat, { at: new Date().toISOString(), seat: v.you, nickname: "我", text }] })),
  };
  // 和服务器一样，待选的选项只发给选择方；另一方只知道有几项。
  const choice = view.action?.choice;
  const shown = view.action && choice && view.action.waitingFor !== view.you ? { ...view, action: { ...view.action, choice: { optionCount: choice.optionCount, waitText: choice.waitText } } } : view;
  return <Table view={shown} pkg={mission ? missionPackage : fixturePackage} actions={actions} connection="online" pings={pings} purse={mission ? missionPurse : null} />;
}
