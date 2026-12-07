import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { MapDefs } from "../table/mapDefs";
import { CELL } from "../table/MapView";

/** 以格为单位的坐标（小数），编辑器的各种工具都用它。 */
export type Pt = { x: number; y: number };

type Props = {
  width: number;
  height: number;
  children: ReactNode;
  onDown?: (p: Pt, e: React.PointerEvent) => void;
  onMove?: (p: Pt, e: React.PointerEvent, pressed: boolean) => void;
  onUp?: (p: Pt, e: React.PointerEvent) => void;
  onDropData?: (p: Pt, e: React.DragEvent) => void;
  onLeave?: () => void;
};

/**
 * 编辑器画布：滚轮缩放，中键、右键或按住空格拖动平移；左键交给工具。
 * 子元素画在按格换算好的坐标系里（一格 = CELL）。
 */
export function Canvas({ width, height, children, onDown, onMove, onUp, onDropData, onLeave }: Props) {
  const boxRef = useRef<HTMLDivElement>(null);
  const [view, setView] = useState({ k: 1, tx: 0, ty: 0 });
  const viewRef = useRef(view);
  viewRef.current = view;
  const pan = useRef<{ x: number; y: number; tx: number; ty: number } | null>(null);
  const pressed = useRef(false);
  const space = useRef(false);
  const userMoved = useRef(false);

  useLayoutEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    userMoved.current = false;
    const fit = () => {
      if (userMoved.current) return;
      const r = box.getBoundingClientRect();
      if (!r.width || !r.height) return;
      const k = Math.min(r.width / (width * CELL), r.height / (height * CELL)) * 0.9;
      setView({ k, tx: (r.width - width * CELL * k) / 2, ty: (r.height - height * CELL * k) / 2 });
    };
    fit();
    const ro = new ResizeObserver(fit);
    ro.observe(box);
    return () => ro.disconnect();
  }, [width, height]);

  useEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const onWheel = (e: WheelEvent) => {
      e.preventDefault();
      const r = box.getBoundingClientRect();
      const px = e.clientX - r.left;
      const py = e.clientY - r.top;
      const { k, tx, ty } = viewRef.current;
      const nk = Math.min(6, Math.max(0.15, k * Math.exp(-e.deltaY * 0.0015)));
      userMoved.current = true;
      setView({ k: nk, tx: px - ((px - tx) * nk) / k, ty: py - ((py - ty) * nk) / k });
    };
    const key = (down: boolean) => (e: KeyboardEvent) => {
      if (e.code === "Space" && !(e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement)) {
        space.current = down;
        if (down) e.preventDefault();
      }
    };
    const kd = key(true);
    const ku = key(false);
    box.addEventListener("wheel", onWheel, { passive: false });
    window.addEventListener("keydown", kd);
    window.addEventListener("keyup", ku);
    return () => {
      box.removeEventListener("wheel", onWheel);
      window.removeEventListener("keydown", kd);
      window.removeEventListener("keyup", ku);
    };
  }, []);

  const toPt = (clientX: number, clientY: number): Pt => {
    const r = boxRef.current!.getBoundingClientRect();
    const { k, tx, ty } = viewRef.current;
    return { x: (clientX - r.left - tx) / k / CELL, y: (clientY - r.top - ty) / k / CELL };
  };

  return (
    <div
      className="ed-canvas"
      ref={boxRef}
      onContextMenu={(e) => e.preventDefault()}
      onPointerDown={(e) => {
        (e.currentTarget as Element).setPointerCapture(e.pointerId);
        if (e.button === 1 || e.button === 2 || space.current) {
          pan.current = { x: e.clientX, y: e.clientY, tx: view.tx, ty: view.ty };
          return;
        }
        if (e.button !== 0) return;
        pressed.current = true;
        onDown?.(toPt(e.clientX, e.clientY), e);
      }}
      onPointerMove={(e) => {
        const p = pan.current;
        if (p) {
          userMoved.current = true;
          setView((v) => ({ ...v, tx: p.tx + e.clientX - p.x, ty: p.ty + e.clientY - p.y }));
          return;
        }
        onMove?.(toPt(e.clientX, e.clientY), e, pressed.current);
      }}
      onPointerUp={(e) => {
        if (pan.current) {
          pan.current = null;
          return;
        }
        if (!pressed.current) return;
        pressed.current = false;
        onUp?.(toPt(e.clientX, e.clientY), e);
      }}
      onPointerLeave={onLeave}
      onDragOver={(e) => onDropData && e.preventDefault()}
      onDrop={(e) => {
        if (!onDropData) return;
        e.preventDefault();
        onDropData(toPt(e.clientX, e.clientY), e);
      }}
    >
      <svg width="100%" height="100%">
        <MapDefs />
        <defs>
          <pattern id="ed-grid" width={CELL} height={CELL} patternUnits="userSpaceOnUse">
            <rect width={CELL} height={CELL} fill="#0f1115" />
            <path d={`M${CELL} 0V${CELL}H0`} fill="none" stroke="#262b35" strokeWidth={1} />
          </pattern>
        </defs>
        <g transform={`translate(${view.tx},${view.ty}) scale(${view.k})`}>
          <rect width={width * CELL} height={height * CELL} fill="url(#ed-grid)" stroke="#3a4150" strokeWidth={2} />
          {children}
        </g>
      </svg>
    </div>
  );
}

/** 地图外的格子压暗，编辑时一眼看出地图的形状。 */
export function VoidMask({ terrain }: { terrain: string[] }) {
  const d: string[] = [];
  terrain.forEach((row, y) => {
    for (let x = 0; x < row.length; x++) if (row[x] === "_") d.push(`M${x * CELL} ${y * CELL}h${CELL}v${CELL}h${-CELL}z`);
  });
  return d.length ? <path className="ed-void" d={d.join("")} /> : null;
}

/** 编辑时盖在最上面的细格线，摆板块和刷地形时好对齐。 */
export function GridLines({ width, height }: { width: number; height: number }) {
  const d: string[] = [];
  for (let x = 0; x <= width; x++) d.push(`M${x * CELL} 0V${height * CELL}`);
  for (let y = 0; y <= height; y++) d.push(`M0 ${y * CELL}H${width * CELL}`);
  return <path className="ed-gridlines" d={d.join("")} />;
}
