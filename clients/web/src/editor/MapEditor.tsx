import { useEffect, useRef, useState } from "react";
import { assetUrl } from "../api/rest";
import type { EdgeKind, MapDef, MapImage, ScenarioDef, TileDef } from "../api/types";
import { zhName } from "../table/labels";
import { CELL, Edges, edgeSegment, Terrain, TerrainMarks, TileImage } from "../table/MapView";
import { Canvas, GridLines, VoidMask, type Pt } from "./Canvas";
import { Num, Seg, ZhInput } from "./fields";

type Tool = "tile" | "terrain" | "edge";
type Brush = "." | "~" | "#" | "x" | "_";
type EdgeBrush = EdgeKind | "erase";

const brushes: [Brush, string][] = [
  [".", "普通"],
  ["~", "困难"],
  ["#", "阻挡"],
  ["x", "不可通行"],
  ["_", "地图外"],
];
const edgeBrushes: [EdgeBrush, string][] = [
  ["wall", "墙"],
  ["door", "门"],
  ["blocking", "阻挡边"],
  ["impassable", "不可通行边"],
  ["erase", "擦除"],
];

/** 离格线 0.3 格以内才算点在边上，免得在格子中间误画。 */
function nearestEdge(p: Pt, map: MapDef): string | null {
  const vx = Math.round(p.x);
  const hy = Math.round(p.y);
  const dv = Math.abs(p.x - vx);
  const dh = Math.abs(p.y - hy);
  if (Math.min(dv, dh) > 0.3) return null;
  if (dv < dh) {
    const y = Math.floor(p.y);
    return vx >= 0 && vx <= map.width && y >= 0 && y < map.height ? `v:${vx},${y}` : null;
  }
  const x = Math.floor(p.x);
  return x >= 0 && x < map.width && hy >= 0 && hy <= map.height ? `h:${x},${hy}` : null;
}

const setCell = (terrain: string[], x: number, y: number, c: string) =>
  terrain.map((row, j) => (j === y ? row.slice(0, x) + c + row.slice(x + 1) : row));

/** 改尺寸：多出来的格子补成普通地面，出界的边删掉。 */
function resize(map: MapDef, width: number, height: number): MapDef {
  const terrain = Array.from({ length: height }, (_, y) => (map.terrain[y] ?? "").slice(0, width).padEnd(width, "."));
  // 和后端校验一致：h:x,y 要求 x < 宽、y ≤ 高；v:x,y 要求 x ≤ 宽、y < 高。
  const edges = map.edges.filter((e) => {
    const m = /^([hv]):(\d+),(\d+)$/.exec(e.id);
    if (!m) return false;
    const x = Number(m[2]);
    const y = Number(m[3]);
    return m[1] === "h" ? x < width && y <= height : x <= width && y < height;
  });
  return { ...map, width, height, terrain, edges };
}

/** 板块盖到的格子设为普通（已经刷过的保留），没盖到的设为地图外。 */
async function terrainFromTiles(map: MapDef): Promise<string[]> {
  const covered = await coveredCells(map);
  return map.terrain.map((row, y) =>
    Array.from(row, (c, x) => (covered.has(`${x},${y}`) ? (c === "_" ? "." : c) : "_")).join(""),
  );
}

/** 每格采样 8×8 个点。 */
const SAMPLES = 8;

const loadImage = (src: string) =>
  new Promise<HTMLImageElement>((resolve, reject) => {
    const img = new Image();
    img.onload = () => resolve(img);
    img.onerror = () => reject(new Error(`板块图载入失败：${src}`));
    img.src = src;
  });

/**
 * 按贴图的不透明像素算覆盖：异形板块的外框里，透明的缺角不算盖住。
 * 所有板块按地图上的摆法画到同一张小画布上（和 TileImage 的旋转规则一致），
 * 一格里超过一半采样点不透明才算盖住。JPG 没有透明，整块都算盖住。
 */
async function coveredCells(map: MapDef): Promise<Set<string>> {
  const canvas = document.createElement("canvas");
  canvas.width = map.width * SAMPLES;
  canvas.height = map.height * SAMPLES;
  const ctx = canvas.getContext("2d", { willReadFrequently: true })!;
  const images = map.images ?? [];
  const loaded = await Promise.all(images.map((img) => loadImage(assetUrl(img.assetId))));
  images.forEach((img, i) => {
    const quarter = img.rotation === 90 || img.rotation === 270;
    const iw = (quarter ? img.h : img.w) * SAMPLES;
    const ih = (quarter ? img.w : img.h) * SAMPLES;
    ctx.save();
    ctx.translate((img.x + img.w / 2) * SAMPLES, (img.y + img.h / 2) * SAMPLES);
    ctx.rotate(((img.rotation ?? 0) * Math.PI) / 180);
    ctx.drawImage(loaded[i], -iw / 2, -ih / 2, iw, ih);
    ctx.restore();
  });
  const alpha = ctx.getImageData(0, 0, canvas.width, canvas.height).data;
  const covered = new Set<string>();
  for (let y = 0; y < map.height; y++)
    for (let x = 0; x < map.width; x++) {
      let solid = 0;
      for (let j = 0; j < SAMPLES; j++)
        for (let i = 0; i < SAMPLES; i++) if (alpha[((y * SAMPLES + j) * canvas.width + x * SAMPLES + i) * 4 + 3] > 127) solid++;
      if (solid * 2 > SAMPLES * SAMPLES) covered.add(`${x},${y}`);
    }
  return covered;
}

/**
 * 改小地图前看用这张图的场景：部署格或初始标记物会落到新尺寸外面的，逐条写出场景和位置（审计 TAU-037）。
 * 服务器会拒绝出界的坐标、整包都存不下，所以这种情况不裁，让作者先去场景里移走。
 */
function outsideSpots(scenarios: ScenarioDef[], width: number, height: number): string[] {
  const out = (x: number, y: number) => x >= width || y >= height;
  const at = (x: number, y: number) => `第 ${y + 1} 行第 ${x + 1} 列`;
  return scenarios.flatMap((s) => {
    const spots = [
      // 一个区出界的格子常有好几个：只写第一格和总数，免得一句话列一长串。
      ...(s.zones ?? []).flatMap((z) => {
        const cut = z.cells.filter(([x, y]) => out(x, y));
        return cut.length ? [`部署区「${z.name}」${at(cut[0][0], cut[0][1])}${cut.length > 1 ? `等 ${cut.length} 格` : ""}`] : [];
      }),
      ...(s.tokens ?? []).filter((t) => out(t.x, t.y)).map((t) => `标记物${at(t.x, t.y)}`),
    ];
    return spots.length ? [`场景「${zhName(s)}」的${spots.join("、")}`] : [];
  });
}

export function MapEditor({ map, tiles, scenarios, onChange }: { map: MapDef; tiles: TileDef[]; scenarios: ScenarioDef[]; onChange: (m: MapDef) => void }) {
  const images = map.images ?? [];
  const [tool, setTool] = useState<Tool>(images.length ? "tile" : tiles.length ? "tile" : "terrain");
  const [brush, setBrush] = useState<Brush>("~");
  const [edgeBrush, setEdgeBrush] = useState<EdgeBrush>("wall");
  const [sel, setSel] = useState<number | null>(null);
  const [hover, setHover] = useState<{ cell?: [number, number]; edge?: string } | null>(null);
  const [overlay, setOverlay] = useState(true);
  // 按板块生成地形要先载入所有板块图，期间按钮禁用；载入失败把原因显示在按钮旁边。
  const [filling, setFilling] = useState(false);
  const [fillError, setFillError] = useState<string | null>(null);
  const [sizeError, setSizeError] = useState<string | null>(null);
  const fillFromTiles = () => {
    setFilling(true);
    setFillError(null);
    terrainFromTiles(map)
      .then((terrain) => onChange({ ...map, terrain }), (e) => setFillError(e instanceof Error ? e.message : String(e)))
      .finally(() => setFilling(false));
  };
  const drag = useRef<{ index: number; from: Pt; x: number; y: number } | null>(null);
  // 拖动和连续刷的时候 map 会变，回调里读最新的。
  const mapRef = useRef(map);
  mapRef.current = map;

  const applySize = (width: number, height: number) => {
    setSizeError(null);
    if (width === map.width && height === map.height) return;
    const stuck = outsideSpots(scenarios, width, height);
    if (stuck.length) return setSizeError(`改成 ${width}×${height} 会把这些落到图外，先在场景里移走：${stuck.join("；")}`);
    const next = resize(map, width, height);
    // 一边缩一边放（12×10 改成 6×30）也会裁掉格子，按两边各自留下多少算，不能只比总格数。
    const cut = map.width * map.height - Math.min(width, map.width) * Math.min(height, map.height);
    if (cut > 0) {
      // 普通地面可以补回。标成“地图外”的格子也要算在会丢的地形里。
      const marked = map.terrain.reduce((n, row, y) => n + row.slice(y < height ? width : 0).replaceAll(".", "").length, 0);
      const edges = map.edges.length - next.edges.length;
      const lost = [marked && `${marked} 格地形`, edges && `${edges} 段墙和门`].filter(Boolean);
      if (lost.length && !confirm(`改小会裁掉 ${cut} 格，连同 ${lost.join("、")}。确定改？`)) return;
    }
    onChange(next);
  };

  const setImages = (next: MapImage[]) => onChange({ ...mapRef.current, images: next });
  /** 板块左上角限制在地图里，至少有一格落在地图上。 */
  const clamp = (x: number, y: number, w: number, h: number) => ({
    x: Math.min(map.width - 1, Math.max(1 - w, x)),
    y: Math.min(map.height - 1, Math.max(1 - h, y)),
  });
  const rotate = (i: number) => {
    const img = images[i];
    // 转 90 度时占格的宽高互换，左上角不动。
    setImages(images.map((x, j) => (j === i ? { ...img, w: img.h, h: img.w, rotation: (((img.rotation ?? 0) + 90) % 360) as MapImage["rotation"] } : x)));
  };
  const remove = (i: number) => {
    setImages(images.filter((_, j) => j !== i));
    setSel(null);
  };

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (sel === null || e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement) return;
      if (e.key === "r" || e.key === "R") rotate(sel);
      else if (e.key === "Delete" || e.key === "Backspace") remove(sel);
      else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  });

  const paint = (p: Pt) => {
    const m = mapRef.current;
    if (tool === "terrain") {
      const x = Math.floor(p.x);
      const y = Math.floor(p.y);
      if (x < 0 || y < 0 || x >= m.width || y >= m.height || m.terrain[y][x] === brush) return;
      onChange({ ...m, terrain: setCell(m.terrain, x, y, brush) });
    } else if (tool === "edge") {
      const id = nearestEdge(p, m);
      if (!id) return;
      const rest = m.edges.filter((e) => e.id !== id);
      const current = m.edges.find((e) => e.id === id);
      if (edgeBrush === "erase") {
        if (current) onChange({ ...m, edges: rest });
      } else if (current?.kind !== edgeBrush) {
        onChange({ ...m, edges: [...rest, { id, kind: edgeBrush, open: false }] });
      }
    }
  };

  /** 点到的贴图：后摆的在上面，从后往前找。 */
  const imageAt = (p: Pt) => {
    for (let i = images.length - 1; i >= 0; i--) {
      const img = images[i];
      if (p.x >= img.x && p.x < img.x + img.w && p.y >= img.y && p.y < img.y + img.h) return i;
    }
    return null;
  };

  const art = images.length > 0 || Boolean(map.background);
  const marks = !art || overlay || tool !== "tile";

  return (
    <div className="map-editor">
      <div className="me-bar">
        <input className="ed-title" value={map.name} onChange={(e) => onChange({ ...map, name: e.target.value })} />
        <ZhInput value={map.nameZh} onChange={(v) => onChange({ ...map, nameZh: v })} />
        <span className="me-size">
          <Num value={map.width} min={1} max={256} commitOnBlur onChange={(v) => applySize(v, map.height)} />
          <span className="muted">×</span>
          <Num value={map.height} min={1} max={256} commitOnBlur onChange={(v) => applySize(map.width, v)} />
        </span>
        {sizeError && <span className="error">{sizeError}</span>}
        <Seg value={tool} onChange={setTool} options={[["tile", "板块"], ["terrain", "地形"], ["edge", "墙和门"]]} />
        {tool === "terrain" && <Seg value={brush} onChange={setBrush} options={brushes.map(([b, l]) => [b, <span key={b} className={`brush b${".~#x_".indexOf(b)}`}>{l}</span>])} />}
        {tool === "edge" && <Seg value={edgeBrush} onChange={setEdgeBrush} options={edgeBrushes} />}
        {tool === "tile" && images.length > 0 && (
          <button onClick={fillFromTiles} disabled={filling} title="板块盖到的格子设为地面，其余设为地图外">
            按板块生成地形
          </button>
        )}
        {fillError && <span className="error">{fillError}</span>}
        {art && tool === "tile" && (
          <button className={overlay ? "on" : ""} onClick={() => setOverlay((v) => !v)}>
            标注
          </button>
        )}
      </div>
      <div className="me-body">
        {tool === "tile" && (
          <aside className="me-palette">
            {tiles.length === 0 && <p className="muted">先在「板块」页导入板块图</p>}
            {tiles.map((t) => (
              <div
                key={t.id}
                className="me-tile"
                draggable
                onDragStart={(e) => {
                  e.dataTransfer.setData("text/x-tile", t.id);
                  e.dataTransfer.effectAllowed = "copy";
                }}
                title={`${t.name} · ${t.w}×${t.h}`}
              >
                <img src={assetUrl(t.assetId)} alt="" loading="lazy" style={{ aspectRatio: `${t.w} / ${t.h}` }} draggable={false} />
                <span>{t.name}</span>
              </div>
            ))}
          </aside>
        )}
        <Canvas
          width={map.width}
          height={map.height}
          onDropData={(p, e) => {
            const tile = tiles.find((t) => t.id === e.dataTransfer.getData("text/x-tile"));
            if (!tile) return;
            // 落点算板块中心，再取整到格子。
            const at = clamp(Math.round(p.x - tile.w / 2), Math.round(p.y - tile.h / 2), tile.w, tile.h);
            setImages([...images, { assetId: tile.assetId, ...at, w: tile.w, h: tile.h, rotation: 0 }]);
            setSel(images.length);
          }}
          onDown={(p) => {
            if (tool === "tile") {
              const i = imageAt(p);
              setSel(i);
              if (i !== null) drag.current = { index: i, from: p, x: images[i].x, y: images[i].y };
            } else paint(p);
          }}
          onMove={(p, _e, pressed) => {
            const d = drag.current;
            if (tool === "tile" && d && pressed) {
              const cur = mapRef.current.images ?? [];
              const img = cur[d.index];
              const { x, y } = clamp(d.x + Math.round(p.x - d.from.x), d.y + Math.round(p.y - d.from.y), img?.w ?? 1, img?.h ?? 1);
              if (cur[d.index] && (cur[d.index].x !== x || cur[d.index].y !== y)) setImages(cur.map((img, j) => (j === d.index ? { ...img, x, y } : img)));
              return;
            }
            if (pressed) paint(p);
            if (tool === "terrain") setHover({ cell: [Math.floor(p.x), Math.floor(p.y)] });
            else if (tool === "edge") setHover({ edge: nearestEdge(p, mapRef.current) ?? undefined });
            else setHover(null);
          }}
          onUp={() => (drag.current = null)}
          onLeave={() => setHover(null)}
        >
          {map.background && <TileImage image={map.background} />}
          {images.map((img, i) => (
            <TileImage key={i} image={img} />
          ))}
          {art ? marks && <TerrainMarks map={map} /> : <Terrain map={map} />}
          {marks && <Edges map={map} subtle={art} />}
          <VoidMask terrain={map.terrain} />
          <GridLines width={map.width} height={map.height} />
          {tool === "tile" &&
            images.map((img, i) => (
              <rect key={i} className={sel === i ? "me-img sel" : "me-img"} x={img.x * CELL} y={img.y * CELL} width={img.w * CELL} height={img.h * CELL} />
            ))}
          {hover?.cell && <rect className="me-hover" x={hover.cell[0] * CELL} y={hover.cell[1] * CELL} width={CELL} height={CELL} />}
          {hover?.edge &&
            (() => {
              const s = edgeSegment(hover.edge)!;
              return <line className="me-hover-edge" x1={s[0] * CELL} y1={s[1] * CELL} x2={s[2] * CELL} y2={s[3] * CELL} />;
            })()}
        </Canvas>
        {tool === "tile" && sel !== null && images[sel] && (
          <div className="me-float">
            <button onClick={() => rotate(sel)} title="旋转（R）">
              ⟳ 90°
            </button>
            <button className="danger" onClick={() => remove(sel)} title="删除（Delete）">
              删除
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
