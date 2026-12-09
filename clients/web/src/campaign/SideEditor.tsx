import type { CampaignItem, CampaignSide, CampaignSides, CampaignValue } from "../api/types";

/** 战役两边的座位名，和后端模式预设一致。 */
export const campaignSeatLabel = { p1: "指挥官", p2: "英雄方" } as const;

export const emptySides = (): CampaignSides => ({ p1: { values: [], items: [] }, p2: { values: [], items: [] } });

type Group = string | null;

/** 按出现顺序列出分组，全队共用（null）排最前。 */
function groupsOf(side: CampaignSide): Group[] {
  const seen: Group[] = [null];
  for (const e of [...side.values, ...side.items]) {
    const g = e.group ?? null;
    if (!seen.includes(g)) seen.push(g);
  }
  return seen;
}

/** 提交前整理：去掉没填名称的行，分组名去空格，空分组名算全队共用。 */
export function cleanSides(sides: CampaignSides): CampaignSides {
  const g = (x: string | null | undefined) => x?.trim() || null;
  const side = (s: CampaignSide): CampaignSide => ({
    values: s.values.filter((v) => v.name.trim()).map((v) => ({ ...v, name: v.name.trim(), group: g(v.group) })),
    items: s.items.filter((v) => v.name.trim()).map((v) => ({ ...v, name: v.name.trim(), group: g(v.group) })),
  });
  return { p1: side(sides.p1), p2: side(sides.p2) };
}

/**
 * 一方的战役资料：数值（经验、金钱这类）和物品（带数量），可按角色分组。
 * readOnly 时只显示，用在任务进行中。
 */
export function SideEditor({ side, onChange, readOnly }: { side: CampaignSide; onChange: (s: CampaignSide) => void; readOnly?: boolean }) {
  const setValue = (v: CampaignValue, next: Partial<CampaignValue>) => onChange({ ...side, values: side.values.map((x) => (x === v ? { ...x, ...next } : x)) });
  const setItem = (v: CampaignItem, next: Partial<CampaignItem>) => onChange({ ...side, items: side.items.map((x) => (x === v ? { ...x, ...next } : x)) });
  const rename = (from: Group, to: string) =>
    onChange({
      values: side.values.map((x) => ((x.group ?? null) === from ? { ...x, group: to } : x)),
      items: side.items.map((x) => ((x.group ?? null) === from ? { ...x, group: to } : x)),
    });
  const groups = groupsOf(side);

  return (
    <div className="side-editor">
      {groups.map((g) => {
        const values = side.values.filter((v) => (v.group ?? null) === g);
        const items = side.items.filter((v) => (v.group ?? null) === g);
        if (g === null && readOnly && !values.length && !items.length) return null;
        return (
          <section key={g === null ? "team" : `g:${g}`} className={g === null ? "side-group team" : "side-group"}>
            {g !== null && (readOnly ? <h4>{g}</h4> : <input className="group-name" value={g} placeholder="分组名称" onChange={(e) => rename(g, e.target.value)} />)}
            <ul>
              {values.map((v, i) => (
                <li key={`v${i}`} className="cv">
                  {readOnly ? (
                    <>
                      <span>{v.name}</span>
                      <b>{v.value}</b>
                    </>
                  ) : (
                    <>
                      <input value={v.name} placeholder="名称" onChange={(e) => setValue(v, { name: e.target.value })} />
                      <input className="num" type="number" value={v.value} onChange={(e) => setValue(v, { value: Number(e.target.value) || 0 })} />
                      <button className="row-remove" title="删掉这一行" onClick={() => onChange({ ...side, values: side.values.filter((x) => x !== v) })}>
                        ×
                      </button>
                    </>
                  )}
                </li>
              ))}
              {items.map((v, i) => (
                <li key={`i${i}`} className="ci">
                  {readOnly ? (
                    <>
                      <span>{v.name}</span>
                      {v.count !== 1 && <small>×{v.count}</small>}
                    </>
                  ) : (
                    <>
                      <input value={v.name} placeholder="物品" onChange={(e) => setItem(v, { name: e.target.value })} />
                      <span className="times">×</span>
                      <input className="num" type="number" min={0} value={v.count} onChange={(e) => setItem(v, { count: Math.max(0, Math.round(Number(e.target.value) || 0)) })} />
                      <button className="row-remove" title="删掉这一行" onClick={() => onChange({ ...side, items: side.items.filter((x) => x !== v) })}>
                        ×
                      </button>
                    </>
                  )}
                </li>
              ))}
            </ul>
            {!readOnly && (
              <div className="side-add">
                <button className="ghost" onClick={() => onChange({ ...side, values: [...side.values, { name: "", value: 0, group: g }] })}>
                  + 数值
                </button>
                <button className="ghost" onClick={() => onChange({ ...side, items: [...side.items, { name: "", count: 1, group: g }] })}>
                  + 物品
                </button>
              </div>
            )}
          </section>
        );
      })}
      {!readOnly && (
        <button
          className="ghost add-side-group"
          onClick={() => {
            // 分组靠条目上的 group 存在，新分组先带一行空数值。
            const name = `分组 ${groups.length}`;
            onChange({ ...side, values: [...side.values, { name: "", value: 0, group: name }] });
          }}
        >
          + 分组
        </button>
      )}
    </div>
  );
}

/** 两份资料之间的变化，给任务记录看：数值写"旧 → 新"，物品写增减。 */
export function sideChanges(before: CampaignSide, after: CampaignSide): string[] {
  const key = (e: { name: string; group?: string | null }) => `${e.group ?? ""}\u0000${e.name}`;
  const label = (e: { name: string; group?: string | null }) => (e.group ? `${e.group} ${e.name}` : e.name);
  const out: string[] = [];
  const bv = new Map(before.values.map((v) => [key(v), v]));
  for (const v of after.values) {
    const old = bv.get(key(v));
    if (!old) out.push(`${label(v)} ${v.value}`);
    else if (old.value !== v.value) out.push(`${label(v)} ${old.value} → ${v.value}`);
    bv.delete(key(v));
  }
  for (const v of bv.values()) out.push(`${label(v)} 删除`);
  const bi = new Map(before.items.map((v) => [key(v), v.count]));
  for (const v of after.items) {
    const d = v.count - (bi.get(key(v)) ?? 0);
    if (d) out.push(`${label(v)} ${d > 0 ? "+" : ""}${d}`);
    bi.delete(key(v));
  }
  for (const [k, n] of bi) if (n) out.push(`${k.replace("\u0000", " ").trim()} -${n}`);
  return out;
}
