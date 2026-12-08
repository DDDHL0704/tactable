import type { MapDef } from "../api/types";
import { MapDefs } from "./mapDefs";
import { CELL, TileBase, TileImage, Terrain } from "./MapView";

/** 大厅里的地图预览：只画板块和地形，不带棋子和交互。 */
export function MapThumb({ map }: { map: MapDef }) {
  const w = map.width * CELL;
  const h = map.height * CELL;
  return (
    <svg className="map-thumb" viewBox={`${-CELL / 2} ${-CELL / 2} ${w + CELL} ${h + CELL}`} preserveAspectRatio="xMidYMid meet">
      <MapDefs />
      <TileBase map={map} />
      {map.images?.length ? map.images.map((im, i) => <TileImage key={i} image={im} />) : <Terrain map={map} />}
    </svg>
  );
}
