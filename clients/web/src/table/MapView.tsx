import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ConditionDef, Figure, MapDef, ReachCell, Seat, Token, UnitDef } from "../api/types";

/** 一格在 SVG 里的边长。所有坐标都按格换算，缩放交给外层 transform。 */
export const CELL = 48;

export type Ping = { id: number; x: number; y: number; seat: Seat | null };

type Props = {
  map: MapDef;
  figures: Figure[];
  tokens: Token[];
  units: Map<string, UnitDef>;
  conditions: Map<string, ConditionDef>;
  groupsActivated: Set<string>;
  selectedId: string | null;
  reach: ReachCell[] | null;
  losLines: [number, number, number, number][] | null;
  pings: Ping[];
  onSelectFigure: (figureId: string | null, e: { altKey: boolean; shiftKey: boolean }) => void;
  onCellClick: (x: number, y: number, e: { altKey: boolean; shiftKey: boolean }) => void;
  onFigureDrop: (figureId: string, x: number, y: number) => void;
  onTokenDrop: (tokenId: string, x: number, y: number) => void;
};

type Drag =
  | { kind: "pan"; startX: number; startY: number; tx: number; ty: number; moved: boolean }
  | { kind: "figure" | "token"; id: string; startX: number; startY: number; moved: boolean; cell: [number, number] | null };

export function MapView(props: Props) {
  const { map } = props;
  const boxRef = useRef<HTMLDivElement>(null);
  const [view, setView] = useState({ k: 1, tx: 0, ty: 0 });
  const viewRef = useRef(view);
  viewRef.current = view;
  const drag = useRef<Drag | null>(null);
  const [ghost, setGhost] = useState<[number, number] | null>(null);

  // 换地图时把整张图放进视口。
  useLayoutEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const { width, height } = box.getBoundingClientRect();
    const k = Math.min(width / (map.width * CELL), height / (map.height * CELL)) * 0.94;
    setView({ k, tx: (width - map.width * CELL * k) / 2, ty: (height - map.height * CELL * k) / 2 });
  }, [map.id, map.width, map.height]);

  // 滚轮缩放要阻止页面滚动，React 的 onWheel 是被动监听，只能挂原生事件。
  useEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const onWheel = (e: WheelEvent) => {
      e.preventDefault();
      const rect = box.getBoundingClientRect();
      const px = e.clientX - rect.left;
      const py = e.clientY - rect.top;
      const { k, tx, ty } = viewRef.current;
      const nk = Math.min(4, Math.max(0.25, k * Math.exp(-e.deltaY * 0.0015)));
      setView({ k: nk, tx: px - ((px - tx) * nk) / k, ty: py - ((py - ty) * nk) / k });
    };
    box.addEventListener("wheel", onWheel, { passive: false });
    return () => box.removeEventListener("wheel", onWheel);
  }, []);

  const cellAt = (clientX: number, clientY: number): [number, number] | null => {
    const rect = boxRef.current!.getBoundingClientRect();
    const { k, tx, ty } = viewRef.current;
    const x = Math.floor((clientX - rect.left - tx) / k / CELL);
    const y = Math.floor((clientY - rect.top - ty) / k / CELL);
    if (x < 0 || y < 0 || x >= map.width || y >= map.height) return null;
    return [x, y];
  };

  const onPointerDown = (e: React.PointerEvent) => {
    if (e.button !== 0) return;
    const target = (e.target as Element).closest("[data-figure],[data-token]");
    const figureId = target?.getAttribute("data-figure");
    const tokenId = target?.getAttribute("data-token");
    if (figureId) drag.current = { kind: "figure", id: figureId, startX: e.clientX, startY: e.clientY, moved: false, cell: null };
    else if (tokenId) drag.current = { kind: "token", id: tokenId, startX: e.clientX, startY: e.clientY, moved: false, cell: null };
    else drag.current = { kind: "pan", startX: e.clientX, startY: e.clientY, tx: view.tx, ty: view.ty, moved: false };
    (e.currentTarget as Element).setPointerCapture(e.pointerId);
  };

  const onPointerMove = (e: React.PointerEvent) => {
    const d = drag.current;
    if (!d) return;
    const dx = e.clientX - d.startX;
    const dy = e.clientY - d.startY;
    // 移动不到 4 像素算点击，避免手抖把点击变成拖动。
    if (!d.moved && Math.hypot(dx, dy) < 4) return;
    d.moved = true;
    if (d.kind === "pan") {
      setView((v) => ({ ...v, tx: d.tx + dx, ty: d.ty + dy }));
    } else {
      d.cell = cellAt(e.clientX, e.clientY);
      setGhost(d.cell);
    }
  };

  const onPointerUp = (e: React.PointerEvent) => {
    const d = drag.current;
    drag.current = null;
    setGhost(null);
    if (!d) return;
    if (d.kind === "pan") {
      if (d.moved) return;
      const cell = cellAt(e.clientX, e.clientY);
      if (cell) props.onCellClick(cell[0], cell[1], { altKey: e.altKey, shiftKey: e.shiftKey });
      else props.onSelectFigure(null, { altKey: e.altKey, shiftKey: e.shiftKey });
      return;
    }
    if (!d.moved) {
      if (d.kind === "figure") props.onSelectFigure(d.id, { altKey: e.altKey, shiftKey: e.shiftKey });
      return;
    }
    if (!d.cell) return;
    if (d.kind === "figure") props.onFigureDrop(d.id, d.cell[0], d.cell[1]);
    else props.onTokenDrop(d.id, d.cell[0], d.cell[1]);
  };

  const dragging = drag.current && drag.current.kind !== "pan" ? drag.current.id : null;

  return (
    <div className="map" ref={boxRef} onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerUp}>
      <svg width="100%" height="100%">
        <defs>
          <pattern id="hatch" width="8" height="8" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
            <line x1="0" y1="0" x2="0" y2="8" stroke="var(--difficult-line)" strokeWidth="3" />
          </pattern>
        </defs>
        <g transform={`translate(${view.tx},${view.ty}) scale(${view.k})`}>
          {map.background && (
            <image
              href={assetUrl(map.background.assetId)}
              x={map.background.x * CELL}
              y={map.background.y * CELL}
              width={map.background.w * CELL}
              height={map.background.h * CELL}
              opacity={map.background.opacity ?? 1}
              preserveAspectRatio="none"
            />
          )}
          <Terrain map={map} />
          {props.reach && <Reach cells={props.reach} />}
          <Edges map={map} />
          {props.tokens.map((t) => (
            <TokenMark key={t.id} token={t} faded={dragging === t.id} />
          ))}
          {props.figures.map((f) =>
            f.x === null || f.y === null || f.defeated ? null : (
              <FigureMark
                key={f.id}
                figure={f}
                unit={props.units.get(f.unitDefId)}
                conditions={props.conditions}
                activated={props.groupsActivated.has(f.groupId)}
                selected={props.selectedId === f.id}
                faded={dragging === f.id}
              />
            ),
          )}
          {props.losLines?.map(([x1, y1, x2, y2], i) => (
            <line key={i} className="los" x1={x1 * CELL} y1={y1 * CELL} x2={x2 * CELL} y2={y2 * CELL} />
          ))}
          {ghost && <rect className="ghost" x={ghost[0] * CELL} y={ghost[1] * CELL} width={CELL} height={CELL} rx={6} />}
          {props.pings.map((p) => (
            <circle key={p.id} className={`ping ${p.seat ?? ""}`} cx={(p.x + 0.5) * CELL} cy={(p.y + 0.5) * CELL} r={CELL / 2} />
          ))}
        </g>
      </svg>
    </div>
  );
}

function Terrain({ map }: { map: MapDef }) {
  const cells: React.ReactNode[] = [];
  map.terrain.forEach((row, y) => {
    for (let x = 0; x < map.width; x++) {
      const c = row[x] ?? "_";
      if (c === "_") continue;
      const common = { x: x * CELL, y: y * CELL, width: CELL, height: CELL };
      cells.push(<rect key={`${x},${y}`} className={`cell t-${terrainClass(c)}`} {...common} />);
      if (c === "~") cells.push(<rect key={`${x},${y}h`} {...common} fill="url(#hatch)" pointerEvents="none" />);
    }
  });
  return <g>{cells}</g>;
}

const terrainClass = (c: string) => ({ ".": "floor", "~": "difficult", "#": "block", x: "pit" })[c] ?? "floor";

/** 边 id 换成格点线段：h:x,y 是格子 (x,y) 的上边，v:x,y 是左边。 */
export function edgeSegment(id: string): [number, number, number, number] | null {
  const m = /^([hv]):(-?\d+),(-?\d+)$/.exec(id);
  if (!m) return null;
  const x = Number(m[2]);
  const y = Number(m[3]);
  return m[1] === "h" ? [x, y, x + 1, y] : [x, y, x, y + 1];
}

function Edges({ map }: { map: MapDef }) {
  return (
    <g>
      {map.edges.map((e) => {
        const s = edgeSegment(e.id);
        if (!s) return null;
        const cls = e.kind === "door" ? (e.open ? "edge door open" : "edge door") : `edge ${e.kind}`;
        return <line key={e.id} className={cls} x1={s[0] * CELL} y1={s[1] * CELL} x2={s[2] * CELL} y2={s[3] * CELL} />;
      })}
    </g>
  );
}

function Reach({ cells }: { cells: ReachCell[] }) {
  return (
    <g pointerEvents="none">
      {cells.map((c) => (
        <g key={`${c.x},${c.y}`}>
          <rect className={c.canEnd ? "reach" : "reach pass"} x={c.x * CELL + 3} y={c.y * CELL + 3} width={CELL - 6} height={CELL - 6} rx={6} />
          <text className="reach-cost" x={(c.x + 1) * CELL - 7} y={(c.y + 1) * CELL - 7}>
            {c.cost}
          </text>
        </g>
      ))}
    </g>
  );
}

function FigureMark(p: {
  figure: Figure;
  unit: UnitDef | undefined;
  conditions: Map<string, ConditionDef>;
  activated: boolean;
  selected: boolean;
  faded: boolean;
}) {
  const f = p.figure;
  const cx = (f.x! + f.w / 2) * CELL;
  const cy = (f.y! + f.h / 2) * CELL;
  const r = (Math.min(f.w, f.h) * CELL) / 2 - 5;
  const hp = p.unit ? p.unit.health - f.damage : null;
  const cls = ["figure", f.owner, p.activated && "activated", p.selected && "selected", p.faded && "faded"].filter(Boolean).join(" ");
  return (
    <g className={cls} data-figure={f.id}>
      <circle cx={cx} cy={cy} r={r} />
      <text className="figure-name" x={cx} y={cy - 2}>
        {p.unit?.name.slice(0, 2) ?? "?"}
      </text>
      <text className="figure-no" x={cx} y={cy + 12}>
        {f.label}
      </text>
      {hp !== null && (
        <g>
          <circle className="hp" cx={cx + r * 0.78} cy={cy + r * 0.78} r={9} />
          <text className="hp-text" x={cx + r * 0.78} y={cy + r * 0.78 + 4}>
            {hp}
          </text>
        </g>
      )}
      {f.conditions.map((c, i) => (
        <circle key={c} cx={cx - r * 0.7 + i * 9} cy={cy - r * 0.85} r={4.5} fill={p.conditions.get(c)?.color ?? "#999"} />
      ))}
    </g>
  );
}

function TokenMark({ token, faded }: { token: Token; faded: boolean }) {
  const x = token.x * CELL;
  const y = token.y * CELL;
  return (
    <g className={faded ? "token faded" : "token"} data-token={token.id}>
      <rect x={x + 9} y={y + 9} width={CELL - 18} height={CELL - 18} rx={5} fill={token.color ?? "#aaa"} />
      <text x={x + CELL / 2} y={y + CELL / 2 + 4}>
        {token.faceUp ? token.label.slice(0, 1) : "?"}
      </text>
    </g>
  );
}
