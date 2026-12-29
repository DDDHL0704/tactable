import { useMemo, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, OpenGroupChoice, UnitDef } from "../api/types";
import { finger } from "../ui/finger";
import { UnitBasics } from "./HeroVitals";
import { origName, zhName } from "./labels";
import { useUnitPeek } from "./Peek";

type Candidate = OpenGroupChoice["candidates"][number];

/** 名单占掉几个名额：共用的几份合起来算一个，其余一份一个。 */
export function slotsUsed(picked: readonly string[], candidates: readonly Candidate[]) {
  const shared = new Set(candidates.filter((c) => c.shared).map((c) => c.unitDefId));
  return picked.filter((id) => !shared.has(id)).length + (picked.some((id) => shared.has(id)) ? 1 : 0);
}

/** 还能不能再带一份：牌还有剩，加上去也不超名额。 */
export const canAdd = (id: string, picked: readonly string[], ask: OpenGroupChoice) => {
  const c = ask.candidates.find((x) => x.unitDefId === id);
  return Boolean(c && picked.filter((x) => x === id).length < c.remaining && slotsUsed([...picked, id], ask.candidates) <= ask.count);
};

/** 底下的空位：共用的几份摆在同一个位子里，没填的是 null。 */
export function trayOf(picked: readonly string[], ask: OpenGroupChoice): (string[] | null)[] {
  const shared = new Set(ask.candidates.filter((c) => c.shared).map((c) => c.unitDefId));
  const seats: string[][] = [];
  let common: string[] | null = null;
  for (const id of picked) {
    if (!shared.has(id)) seats.push([id]);
    else if (common) common.push(id);
    else seats.push((common = [id]));
  }
  return [...seats, ...Array<null>(Math.max(0, ask.count - seats.length)).fill(null)];
}

/** 开局前指挥官方暗中挑几组开放组：只在自己这边加减，挑齐了一次交上去。收起来可以先看地图。 */
export function OpenGroups({ ask, units, pkg, sending, onConfirm }: { ask: OpenGroupChoice; units: Map<string, UnitDef>; pkg: ContentPackage; sending: boolean; onConfirm: (unitDefIds: string[]) => void }) {
  const [picked, setPicked] = useState<string[]>([]);
  const [folded, setFolded] = useState(false);
  // 触屏没有悬停：第一下放大看牌，再点同一张才带上。
  const [seen, setSeen] = useState<string | null>(null);
  const { bind, layer } = useUnitPeek(pkg);
  const list = useMemo(
    () => ask.candidates.flatMap((c) => (units.has(c.unitDefId) ? [{ ...c, unit: units.get(c.unitDefId)! }] : [])).sort((a, b) => a.cost - b.cost || zhName(a.unit).localeCompare(zhName(b.unit), "zh")),
    [ask, units],
  );
  const used = slotsUsed(picked, ask.candidates);
  const full = used === ask.count;
  const add = (id: string) => canAdd(id, picked, ask) && setPicked([...picked, id]);
  const drop = (id: string) => setPicked(picked.filter((_, i) => i !== picked.lastIndexOf(id)));
  const tap = (id: string) => {
    if (finger.touching() && seen !== id) return setSeen(id);
    if (picked.includes(id)) setPicked(picked.filter((x) => x !== id));
    else add(id);
  };
  const confirm = (
    <button className="primary" disabled={!full || sending} onClick={() => onConfirm(picked)}>
      {full ? "就带这些" : `还差 ${ask.count - used} 组`}
    </button>
  );
  if (folded)
    return (
      <div className="open-groups-tab">
        <button onClick={() => setFolded(false)}>回去选开放组</button>
        {confirm}
      </div>
    );
  return (
    <div className="modal-backdrop">
      <section className="open-groups" role="dialog" aria-label="选开放组">
        <header>
          <h2>暗中带上 {ask.count} 组</h2>
          <p>开打后花威胁部署，上场前对方看不到</p>
          <button className="ghost" onClick={() => setFolded(true)}>
            先看地图
          </button>
        </header>
        <ul>
          {list.map((c) => {
            const n = picked.filter((id) => id === c.unitDefId).length;
            const more = canAdd(c.unitDefId, picked, ask);
            return (
              // 挑满了别的牌照样能指着看，所以按钮不真的禁用。
              <li key={c.unitDefId} {...bind(c.unit, "p1")}>
                <button className="og-card" aria-pressed={n > 0} aria-disabled={!n && !more} onClick={() => tap(c.unitDefId)}>
                  <span className="og-art">{c.unit.image ? <img src={assetUrl(c.unit.image)} alt="" loading="lazy" /> : zhName(c.unit).slice(0, 1)}</span>
                  <b className="og-cost">{c.cost}</b>
                  <strong title={origName(c.unit)}>
                    {zhName(c.unit)}
                    {c.unit.figures > 1 && <small>{c.unit.figures} 枚</small>}
                  </strong>
                  <UnitBasics face={c.unit} pkg={pkg} />
                </button>
                {n > 0 && c.remaining > 1 && (
                  <button className="og-more" disabled={!more} aria-label={`再带一份${zhName(c.unit)}`} onClick={() => add(c.unitDefId)}>
                    {n} 份{more && " +"}
                  </button>
                )}
              </li>
            );
          })}
        </ul>
        <footer>
          {trayOf(picked, ask).map((ids, i) =>
            ids ? (
              <span key={i} className="og-seat">
                {ids.map((id, k) => (
                  <button key={k} title="拿掉" onClick={() => drop(id)}>
                    {zhName(units.get(id)!)}
                    <i aria-hidden>×</i>
                  </button>
                ))}
              </span>
            ) : (
              <span key={i} className="og-seat empty" />
            ),
          )}
          {confirm}
        </footer>
        {layer}
      </section>
    </div>
  );
}
