import { useMemo, useState } from "react";
import { assetUrl } from "../api/rest";
import type { ContentPackage, OpenGroupChoice, UnitDef } from "../api/types";
import { finger } from "../ui/finger";
import { UnitBasics } from "./HeroVitals";
import { origName, zhName } from "./labels";
import { useUnitPeek } from "./Peek";

type Candidate = OpenGroupChoice["candidates"][number];

/** 这种牌还剩几张。只有一张、又没被用掉的不写。 */
export const stockText = ({ remaining, total }: Pick<Candidate, "remaining" | "total">) =>
  !total || (total === 1 && remaining === 1) ? null : remaining < total ? `剩 ${remaining} 张，共 ${total} 张` : `共 ${total} 张`;

/** 合占一个名额的牌要说清楚：不说的话，加了几份还显示“还差 1 组”，像是没算上（审计二 146～152）。 */
export function sharedText(c: Candidate, candidates: readonly Candidate[], nameOf: (id: string) => string) {
  if (!c.shared) return null;
  if (c.remaining > 1) return "带几份都只占 1 组";
  const mates = candidates.filter((x) => x.shared && x.unitDefId !== c.unitDefId).map((x) => nameOf(x.unitDefId));
  return mates.length ? `和${mates.join("、")}合占 1 组` : null;
}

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
  // 触屏没有悬停：手指点牌是放大看，带上靠牌角的“＋”，拿掉在底下点。鼠标照旧点牌就带上、再点拿掉。
  const [touch] = useState(() => globalThis.matchMedia?.("(any-pointer: coarse)").matches ?? false);
  const { bind, layer } = useUnitPeek(pkg);
  const list = useMemo(
    () =>
      // 用完了的也留在原来该在的位置，压暗写原因：找的人一眼看到它，不会以为漏了一种（用户 12-31）。
      [...ask.candidates.map((c) => ({ ...c, gone: null })), ...(ask.unavailable ?? []).map((c) => ({ ...c, remaining: 0, shared: false, gone: c.reason }))]
        .flatMap((c) => (units.has(c.unitDefId) ? [{ ...c, unit: units.get(c.unitDefId)! }] : []))
        .sort((a, b) => a.cost - b.cost || zhName(a.unit).localeCompare(zhName(b.unit), "zh")),
    [ask, units],
  );
  const used = slotsUsed(picked, ask.candidates);
  const full = used === ask.count;
  const add = (id: string) => canAdd(id, picked, ask) && setPicked([...picked, id]);
  const drop = (id: string) => setPicked(picked.filter((_, i) => i !== picked.lastIndexOf(id)));
  const tap = (id: string) => {
    if (touch && finger.touching()) return;
    if (picked.includes(id)) setPicked(picked.filter((x) => x !== id));
    else add(id);
  };
  // 看地图和确认并排、一样大，收起来以后还在原处。
  const acts = (
    <div className={folded ? "og-acts folded" : "og-acts"}>
      <button onClick={() => setFolded(!folded)}>{folded ? "回去选开放组" : "先看地图"}</button>
      <button className="primary" disabled={!full || sending} onClick={() => onConfirm(picked)}>
        {full ? "就带这些" : `还差 ${ask.count - used} 组`}
      </button>
    </div>
  );
  if (folded) return acts;
  return (
    <div className="modal-backdrop">
      <section className="open-groups" role="dialog" aria-label="选开放组">
        <header>
          <h2>暗中带上 {ask.count} 组</h2>
          <p>开打后花威胁部署，上场前对方看不到</p>
        </header>
        <ul>
          {list.map((c) => {
            const n = picked.filter((id) => id === c.unitDefId).length;
            const more = canAdd(c.unitDefId, picked, ask);
            const stock = c.gone ?? stockText(c);
            const joint = c.gone === null && sharedText(c, ask.candidates, (id) => (units.has(id) ? zhName(units.get(id)!) : id));
            const face = (
              <>
                <span className="og-art">{c.unit.image ? <img src={assetUrl(c.unit.image)} alt="" loading="lazy" /> : zhName(c.unit).slice(0, 1)}</span>
                <b className="og-cost">{c.cost}</b>
                <strong title={origName(c.unit)}>
                  {zhName(c.unit)}
                  {c.unit.figures > 1 && <small>{c.unit.figures} 枚</small>}
                </strong>
                {stock && <span className="og-stock">{stock}</span>}
                {joint && <span className="og-stock">{joint}</span>}
                <UnitBasics face={c.unit} pkg={pkg} />
              </>
            );
            return (
              // 放大只认牌面，不挂在整格上：不然手指点“＋”也弹大图，把别的牌盖住。
              <li key={c.unitDefId}>
                {c.gone !== null ? (
                  <div className="og-card gone" {...bind(c.unit, "p1")}>
                    {face}
                  </div>
                ) : (
                  // 挑满了别的牌照样能指着看，所以按钮不真的禁用。
                  <button className="og-card" aria-pressed={n > 0} aria-disabled={!n && !more} onClick={() => tap(c.unitDefId)} {...bind(c.unit, "p1")}>
                    {face}
                  </button>
                )}
                {(n ? c.remaining > 1 : more && touch) && (
                  <button className="og-more" disabled={!more} aria-label={`${n ? "再带一份" : "带上"}${zhName(c.unit)}`} onClick={() => add(c.unitDefId)}>
                    {[n > 0 && `${n} 份`, more && "+"].filter(Boolean).join(" ")}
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
                {/* 同名的并成一个键，点一下少一份：一份一个摞起来，手机上又矮又占地方。 */}
                {[...new Set(ids)].map((id) => {
                  const n = ids.filter((x) => x === id).length;
                  return (
                    <button key={id} title={n > 1 ? "拿掉一份" : "拿掉"} onClick={() => drop(id)}>
                      {zhName(units.get(id)!)}
                      {n > 1 && ` ${n} 份`}
                      <i aria-hidden>×</i>
                    </button>
                  );
                })}
              </span>
            ) : (
              <span key={i} className="og-seat empty" />
            ),
          )}
          {acts}
        </footer>
        {layer}
      </section>
    </div>
  );
}
