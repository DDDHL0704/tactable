// 鼠标指着地图上的棋子、标记和门，旁边马上写出它叫什么。手指点一下看的是详情，不走这里。

import { useEffect, useState, type MutableRefObject } from "react";
import type { Figure, Group, MapDef, Token, TokenDef, UnitDef } from "../api/types";
import type { StoryRegion } from "../campaign/story";
import { tokenRules } from "./hints";
import { figureName, isTokenBack, markersText, sayFigure, tokenName } from "./labels";
import type { MapHint } from "./MapView";
import type { DoorObject } from "./objects";
import { tokenIconKind } from "./tokenIcons";

/** 指着的东西。x、y 是它在地图上的位置，相对地图左上角，像素。 */
export type Pointed = { kind: "figure" | "token" | "door"; id: string; x: number; y: number };

export type Scene = {
  figures: Figure[];
  tokens: Token[];
  /** 门的编号可能是整扇门的，也可能是其中一条边的。 */
  doors: DoorObject[];
  units: Map<string, UnitDef>;
  tokenDefs: Map<string, TokenDef>;
  map: MapDef;
  hints: MapHint[];
  /** 指挥官方现在启用的部署区。 */
  zones: StoryRegion[];
  names: Parameters<typeof tokenRules>[3];
  /** 给了就按组认：只有它一枚叫这个名字的不写编号。 */
  groups?: Group[];
};

/** 第一项是名字，后面是现在就管用的几句说明；认不出是什么就返回空。 */
export function describe(p: Pick<Pointed, "kind" | "id">, s: Scene): string[] {
  if (p.kind === "figure") {
    const f = s.figures.find((x) => x.id === p.id);
    return f ? [s.groups ? sayFigure(f, s.units, { groups: s.groups, figures: s.figures }) : figureName(f, s.units), ...(f.flags.incapacitated ? ["失去行动能力"] : [])] : [];
  }
  if (p.kind === "door") {
    const d = s.doors.find((x) => x.id === p.id || x.edgeIds.includes(p.id));
    if (!d) return [];
    const pass = s.hints.find((h) => h.edgeId && d.edgeIds.includes(h.edgeId))?.text;
    return [d.name ?? "门", ...(d.open ? ["开着"] : d.shut ? ["锁着"] : []), ...(pass ? [pass] : [])];
  }
  const t = s.tokens.find((x) => x.id === p.id);
  if (!t) return [];
  const def = t.defId ? s.tokenDefs.get(t.defId) : undefined;
  // 不知道正面是什么的，写服务器给的那个不泄底的名字（“暗面标记”），不能指着什么都不出。
  if (!t.faceUp) return [isTokenBack(t) ? `${tokenName({ ...t, faceUp: true }, def)}（背面）` : t.label];
  // 部署点只在确定启用时说一声：有的部署区不按标记所在的格子写，对不上不等于没启用。
  const ready = tokenIconKind(def) === "deploy" && s.zones.some((z) => z.cells.some(([x, y]) => x === t.x && y === t.y));
  return [tokenName(t, def), ...(ready ? ["已启用"] : []), ...tokenRules(t, def, s.map, s.names), ...(t.markers?.length ? [markersText(t.markers)] : [])];
}

/** 自己记指着什么，鼠标在地图上动不用整张桌子重画。地图通过 point 告诉它。 */
export function MapTip({ point, tell }: { point: MutableRefObject<((p: Pointed | null) => void) | null>; tell: (p: Pointed) => string[] }) {
  const [at, setAt] = useState<Pointed | null>(null);
  useEffect(() => {
    point.current = setAt;
    return () => void (point.current = null);
  }, [point]);
  const [name, ...notes] = at ? tell(at) : [];
  if (!at || !name) return null;
  return (
    // 顶上放不下就写在下面。
    <div className={at.y < 90 ? "map-tip under" : "map-tip"} style={{ left: `clamp(90px, ${Math.round(at.x)}px, 100% - 90px)`, top: Math.round(at.y) }}>
      <b>{name}</b>
      {notes.map((n) => (
        <span key={n}>{n}</span>
      ))}
    </div>
  );
}
