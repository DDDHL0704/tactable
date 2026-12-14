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
  // 部署区没有编号，名字也可能重复。两方各自记住选中区在原数组里的位置。
  const [selected, setSelected] = useState<Partial<Record<Seat, number>>>({});
  const stroke = useRef<{ index: number; add: boolean } | null>(null);
  const ref = useRef(scenario);
  ref.current = scenario;
  // 带剧本的场景，初始标记物和地图都跟剧本绑着：保存时服务器按原样保留标记物，在这里改了也存不住，所以只看不改。
  // 部署区不在剧本里，照常能改。
  const scripted = Boolean(scenario.hasScript);
  if (!map) return <div className="ed-empty">先建一张地图</div>;

  const tokens = scenario.tokens ?? [];
  const zones = scenario.zones ?? [];
  const choices = zones.map((zone, index) => ({ zone, index })).filter(({ zone }) => zone.seat === tool);
  const zoneIndex = tool === "token" ? -1 : selected[tool] ?? choices[0]?.index ?? -1;
  const selectZone = (seat: Seat, index: number) => setSelected({ ...selected, [seat]: index });

  const changeMap = (mapId: string) => {
    if (mapId === map.id) return;
    // 标记物和部署区用的是旧图的坐标，确认换图后才能一起清掉。
    if ((tokens.length || zones.length) && !confirm(`换地图会清空 ${tokens.length} 个标记物和 ${zones.length} 个部署区，确定换图？`)) return;
    setSelected({});
    onChange({ ...scenario, mapId, tokens: [], zones: [] });
  };

  const cellOf = (p: Pt): [number, number] | null => {
    const x = Math.floor(p.x);
    const y = Math.floor(p.y);
    return x >= 0 && y >= 0 && x < map.width && y < map.height ? [x, y] : null;
  };

  const toggleZone = (seat: Seat, cell: [number, number], first: boolean) => {
    const s = ref.current;
    const list = s.zones ?? [];
    const here = ([x, y]: [number, number]) => x === cell[0] && y === cell[1];
    // 第一格定下这一笔刷哪个区、加还是减。新建区到落笔时才追加。
    if (first) {
      const index = zoneIndex < 0 ? list.length : zoneIndex;
      stroke.current = { index, add: !list[index]?.cells.some(here) };
      if (zoneIndex < 0) selectZone(seat, index);
    }
    if (!stroke.current) return;
    const { index, add } = stroke.current;
    const zone = list[index] ?? { seat, name: zoneName[seat], cells: [] };
    if (zone.cells.some(here) === add) return;
    const cells = add ? [...zone.cells, cell] : zone.cells.filter((c) => !here(c));
    // 擦空也保留区名和顺序。连续拖动时，下一格要接着刚刷完的结果改。
    const next = list.slice();
    next[index] = { ...zone, cells };
    ref.current = { ...s, zones: next };
    onChange(ref.current);
  };

  const art = (map.images?.length ?? 0) > 0 || Boolean(map.background);
  const defs = new Map(pkg.tokens.map((t) => [t.id, t]));

  return (
    <div className="map-editor">
      <div className="me-bar">
        <input className="ed-title" value={scenario.name} onChange={(e) => onChange({ ...scenario, name: e.target.value })} />
        <ZhInput value={scenario.nameZh} onChange={(v) => onChange({ ...scenario, nameZh: v })} />
        {pkg.maps.length > 1 && (
          <select value={map.id} disabled={scripted} onChange={(e) => changeMap(e.target.value)}>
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
        {tool === "token" ? (
          <aside className="me-palette tokens">
            {scripted && <p className="muted">标记物由剧本摆放，要改得导出 ZIP 改完再导入</p>}
            {!scripted && pkg.tokens.length === 0 && <p className="muted">先在「标记物」页建标记物</p>}
            {!scripted && pkg.tokens.map((t) => (
              <button key={t.id} className={t.id === tokenId ? "me-token on" : "me-token"} onClick={() => setTokenId(t.id)}>
                <span className="ed-thumb" style={{ ["--c" as string]: t.color ?? undefined }}>
                  {t.image ? <img src={assetUrl(t.image)} alt="" loading="lazy" /> : zhName(t).slice(0, 1)}
                </span>
                <span title={origName(t)}>{zhName(t)}</span>
              </button>
            ))}
          </aside>
        ) : (
          <aside className="me-palette">
            {choices.map(({ zone, index }, i) => (
              <button key={index} className={zoneIndex === index ? "me-token on" : "me-token"} onClick={() => selectZone(tool, index)}>
                <span className="ed-item-meta">{i + 1}</span>
                <span className="ed-item-name" title={zone.name}>{zone.name}</span>
              </button>
            ))}
            <button className={zoneIndex < 0 ? "me-token on" : "me-token"} onClick={() => selectZone(tool, -1)}>+ 新建部署区</button>
          </aside>
        )}
        <Canvas
          width={map.width}
          height={map.height}
          onDown={(p) => {
            const c = cellOf(p);
            if (!c) return;
            if (tool === "token") {
              if (scripted) return;
              const at = tokens.findIndex((t) => t.x === c[0] && t.y === c[1]);
              if (at >= 0) onChange({ ...scenario, tokens: tokens.filter((_, i) => i !== at) });
              else if (tokenId) onChange({ ...scenario, tokens: [...tokens, { defId: tokenId, x: c[0], y: c[1] }] });
            } else toggleZone(tool, c, true);
          }}
          onMove={(p, _e, pressed) => {
            const c = cellOf(p);
            if (pressed && c && tool !== "token") toggleZone(tool, c, false);
          }}
          onUp={() => {
            stroke.current = null;
            // 一笔刷完才清掉擦空的区：刷的途中下标不能变，空区也不该存进内容包。
            const list = ref.current.zones ?? [];
            if (list.some((z) => z.cells.length === 0)) {
              setSelected({});
              onChange({ ...ref.current, zones: list.filter((z) => z.cells.length > 0) });
            }
          }}
        >
          {map.background && <TileImage image={map.background} />}
          {(map.images ?? []).map((img, i) => (
            <TileImage key={i} image={img} />
          ))}
          {art ? <TerrainMarks map={map} /> : <Terrain map={map} />}
          <Edges map={map} subtle={art} />
          <VoidMask terrain={map.terrain} />
          {zones.map((zone, i) => (
            <g key={i} opacity={tool === "token" || i === zoneIndex ? 1 : 0.35}>
              {zone.cells.map(([x, y], j) => (
                <rect key={j} className={`me-zone ${zone.seat}`} x={x * CELL + 2} y={y * CELL + 2} width={CELL - 4} height={CELL - 4} rx={4} />
              ))}
            </g>
          ))}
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
