import type { MapDef, Token, TokenDef } from "../api/types";
import { MapDefs } from "./mapDefs";
import { CELL, isVoid, TileBase, TileImage, Terrain, TokenMark } from "./MapView";

/** 地图预览：只画板块和地形，不带棋子和交互。marks 是要认得出的标记，图缩得再小也看得见它。 */
export function MapThumb({ map, marks }: { map: MapDef; marks?: { token: Token; def: TokenDef | undefined }[] }) {
  const w = map.width * CELL;
  const h = map.height * CELL;
  return (
    <svg className="map-thumb" viewBox={`${-CELL / 2} ${-CELL / 2} ${w + CELL} ${h + CELL}`} preserveAspectRatio="xMidYMid meet">
      <MapDefs />
      <TileBase map={map} />
      {map.images?.length ? map.images.map((im, i) => <TileImage key={i} image={im} />) : <Terrain map={map} />}
      {marks?.map(({ token, def }) => (
        <TokenMark key={token.id} token={token} def={def} faded={false} moving={false} place={{ dx: 0, dy: 0, s: Math.max(1, (map.height + 1) * 0.12) }} />
      ))}
    </svg>
  );
}

/** 在地图上找一块 w×h 格、露出板块最多的窗口：截出来当封面，四周不留大片空白。 */
export function fullestWindow(map: MapDef, w: number, h: number) {
  const [cw, ch] = [Math.min(w, map.width), Math.min(h, map.height)];
  let best = { x: 0, y: 0, w: cw, h: ch, n: -1 };
  for (let y = 0; y + ch <= map.height; y++)
    for (let x = 0; x + cw <= map.width; x++) {
      let n = 0;
      for (let j = y; j < y + ch; j++) for (let i = x; i < x + cw; i++) if (!isVoid(map, i, j)) n++;
      if (n > best.n) best = { x, y, w: cw, h: ch, n };
    }
  return best;
}

/** 地图上截一块当封面，铺满外框；只画落在窗口里的板块图，不多载图片。 */
export function MapCover({ map, w, h, className }: { map: MapDef; w: number; h: number; className?: string }) {
  const c = fullestWindow(map, w, h);
  const images = map.images?.filter((m) => m.x < c.x + c.w && m.x + m.w > c.x && m.y < c.y + c.h && m.y + m.h > c.y) ?? [];
  return (
    <svg className={className} viewBox={`${c.x * CELL} ${c.y * CELL} ${c.w * CELL} ${c.h * CELL}`} preserveAspectRatio="xMidYMid slice" aria-hidden>
      {images.length ? images.map((im, i) => <TileImage key={i} image={im} />) : (
        <>
          <MapDefs />
          <TileBase map={map} />
          <Terrain map={map} />
        </>
      )}
    </svg>
  );
}
