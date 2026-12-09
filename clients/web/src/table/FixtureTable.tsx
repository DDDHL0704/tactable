import { useState } from "react";
import type { Ping } from "./MapView";
import { Table, type TableActions } from "./Table";
import { applyFixtureOp, fixturePackage, fixtureView } from "./fixture";

/**
 * 不连服务器的本地样例，只用来调界面。移动范围和测量没有几何库，返回空结果。
 * 默认坐红方；#/fixture/p2 坐蓝方，看英雄方才有的操作（比如领补给箱）。
 */
export function FixtureTable() {
  const [view, setView] = useState(() => (location.hash === "#/fixture/p2" ? { ...fixtureView, you: "p2" as const } : fixtureView));
  const [pings, setPings] = useState<Ping[]>([]);
  const actions: TableActions = {
    do: async (op) => {
      const r = applyFixtureOp(view, op);
      setView(r.view);
      return r.result;
    },
    takeSeat: async () => ({ ok: true }),
    queryReach: async () => ({ cells: [] }),
    queryMeasure: async () => ({ distance: null, adjacent: false, los: false, losLines: null }),
    ping: (x, y) => {
      const id = Date.now();
      setPings((list) => [...list, { id, x, y, seat: view.you }]);
      setTimeout(() => setPings((list) => list.filter((p) => p.id !== id)), 2200);
    },
    chat: (text) => setView((v) => ({ ...v, chat: [...v.chat, { at: new Date().toISOString(), seat: v.you, nickname: "我", text }] })),
  };
  return <Table view={view} pkg={fixturePackage} actions={actions} connection="online" pings={pings} />;
}
