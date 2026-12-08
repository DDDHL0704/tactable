import { useRef, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, ScenarioDef, Seat } from "../api/types";
import { origName, zhName } from "../table/labels";
import { CELL, Edges, Terrain, TerrainMarks, TileImage } from "../table/MapView";
import { Canvas, GridLines, VoidMask, type Pt } from "./Canvas";
import { Seg, ZhInput } from "./fields";

type Tool = "token" | Seat;
const zoneName: Record<Seat, string> = { p1: "红方部署区", p2: "蓝方部署区" };

export function ScenarioEditor({ scenario, pkg, onChange }: { scenario: ScenarioDef; pkg: ContentPackage; onChange: (s: ScenarioDef) => void }) {
  const map = pkg.maps.find((m) => m.id === scenario.mapId) ?? pkg.maps[0];
  const [tool, setTool] = useState<Tool>("token");
  const [tokenId, setTokenId] = useState(pkg.tokens[0]?.id ?? "");
  // 刷部署区时，按下的第一格决定这一笔是加还是减。
  const stroke = useRef<{ add: boolean; seen: Set<string> } | null>(null);
  const ref = useRef(scenario);
  ref.current = scenario;
  if (!map) return <div className="ed-empty">先建一张地图</div>;

  const tokens = scenario.tokens ?? [];
  const zones = scenario.zones ?? [];
  const zoneCells = (seat: Seat) => new Set((zones.find((z) => z.seat === seat)?.cells ?? []).map(([x, y]) => `${x},${y}`));

  const cellOf = (p: Pt): [number, number] | null => {
    const x = Math.floor(p.x);
    const y = Math.floor(p.y);
    return x >= 0 && y >= 0 && x < map.width && y < map.height ? [x, y] : null;
  };

  const toggleZone = (seat: Seat, x: number, y: number, first: boolean) => {
    const s = ref.current;
    const key = `${x},${y}`;
    const cells = new Set(((s.zones ?? []).find((z) => z.seat === seat)?.cells ?? []).map(([a, b]) => `${a},${b}`));
    if (first) stroke.current = { add: !cells.has(key), seen: new Set() };
    const st = stroke.current;
    if (!st || st.seen.has(key)) return;
    st.seen.add(key);
    if (st.add) cells.add(key);
    else cells.delete(key);
    const list = [...cells].map((k) => k.split(",").map(Number) as [number, number]);
    const others = (s.zones ?? []).filter((z) => z.seat !== seat);
    onChange({ ...s, zones: list.length ? [...others, { seat, name: zoneName[seat], cells: list }] : others });
  };

  const art = (map.images?.length ?? 0) > 0 || Boolean(map.background);
  const defs = new Map(pkg.tokens.map((t) => [t.id, t]));

  return (
    <div className="map-editor">
      <div className="me-bar">
        <input className="ed-title" value={scenario.name} onChange={(e) => onChange({ ...scenario, name: e.target.value })} />
        <ZhInput value={scenario.nameZh} onChange={(v) => onChange({ ...scenario, nameZh: v })} />
        {pkg.maps.length > 1 && (
          <select value={map.id} onChange={(e) => onChange({ ...scenario, mapId: e.target.value, tokens: [], zones: [] })}>
            {pkg.maps.map((m) => (
              <option key={m.id} value={m.id} title={origName(m)}>
                {zhName(m)}
              </option>
            ))}
          </select>
        )}
        <Seg
          value={tool}
          onChange={setTool}
          options={[
            ["token", "标记物"],
            ["p1", <span key="p1" className="zone-label p1">红方部署区</span>],
            ["p2", <span key="p2" className="zone-label p2">蓝方部署区</span>],
          ]}
        />
      </div>
      <div className="me-body">
        {tool === "token" && (
          <aside className="me-palette tokens">
            {pkg.tokens.length === 0 && <p className="muted">先在「标记物」页建标记物</p>}
            {pkg.tokens.map((t) => (
              <button key={t.id} className={t.id === tokenId ? "me-token on" : "me-token"} onClick={() => setTokenId(t.id)}>
                <span className="ed-thumb" style={{ ["--c" as string]: t.color ?? undefined }}>
                  {t.image ? <img src={assetUrl(t.image)} alt="" loading="lazy" /> : zhName(t).slice(0, 1)}
                </span>
                <span title={origName(t)}>{zhName(t)}</span>
              </button>
            ))}
          </aside>
        )}
        <Canvas
          width={map.width}
          height={map.height}
          onDown={(p) => {
            const c = cellOf(p);
            if (!c) return;
            if (tool === "token") {
              const at = tokens.findIndex((t) => t.x === c[0] && t.y === c[1]);
              if (at >= 0) onChange({ ...scenario, tokens: tokens.filter((_, i) => i !== at) });
              else if (tokenId) onChange({ ...scenario, tokens: [...tokens, { defId: tokenId, x: c[0], y: c[1] }] });
            } else toggleZone(tool, c[0], c[1], true);
          }}
          onMove={(p, _e, pressed) => {
            const c = cellOf(p);
            if (pressed && c && tool !== "token") toggleZone(tool, c[0], c[1], false);
          }}
          onUp={() => (stroke.current = null)}
        >
          {map.background && <TileImage image={map.background} />}
          {(map.images ?? []).map((img, i) => (
            <TileImage key={i} image={img} />
          ))}
          {art ? <TerrainMarks map={map} /> : <Terrain map={map} />}
          <Edges map={map} subtle={art} />
          <VoidMask terrain={map.terrain} />
          {(["p1", "p2"] as Seat[]).map((seat) =>
            [...zoneCells(seat)].map((k) => {
              const [x, y] = k.split(",").map(Number);
              return <rect key={`${seat}${k}`} className={`me-zone ${seat}`} x={x * CELL + 2} y={y * CELL + 2} width={CELL - 4} height={CELL - 4} rx={4} />;
            }),
          )}
          <GridLines width={map.width} height={map.height} />
          {tokens.map((t, i) => {
            const def = defs.get(t.defId);
            const cx = (t.x + 0.5) * CELL;
            const cy = (t.y + 0.5) * CELL;
            return (
              <g key={i} className="me-token-mark" style={{ ["--tok" as string]: def?.color ?? "#aaa" }}>
                <circle cx={cx} cy={cy} r={15} />
                {def?.image ? (
                  <image href={assetUrl(def.image)} x={cx - 12} y={cy - 12} width={24} height={24} clipPath="url(#clip-disc)" />
                ) : (
                  <text x={cx} y={cy + 4.5}>
                    {def ? zhName(def).slice(0, 1) : "?"}
                  </text>
                )}
              </g>
            );
          })}
        </Canvas>
      </div>
      <textarea className="me-notes" placeholder="胜利条件、特殊规则" rows={3} value={scenario.notes ?? ""} onChange={(e) => onChange({ ...scenario, notes: e.target.value })} />
    </div>
  );
}
