import { useEffect, useRef, useState } from "react";
import { api, assetUrl } from "../api/rest";
import type { ContentPackage, Op, Plan, Seat } from "../api/types";
import { CardFace } from "./CardArea";

/** 返回操作是否成功：载入失败时不洗牌、不关窗。 */
type Run = (op: Op) => Promise<boolean>;

const blank = (packageId: string): Plan => ({ id: crypto.randomUUID(), name: "开局方案", packageId, groups: [], cards: [] });

/**
 * 开局方案：挑部署组和卡牌，存成方案（只有自己看得到），放到桌面时由服务器一次载入，
 * 一次撤销就能整批撤掉。点单位或卡加一份，点右上角的数字减一份。
 */
export function PlanBuilder({ pkg, seat, deckId, run, onClose }: { pkg: ContentPackage; seat: Seat; deckId: string; run: Run; onClose: () => void }) {
  const units = pkg.units.filter((u) => !u.side || u.side === seat);
  const cards = pkg.cards.filter((c) => !c.side || c.side === seat);
  const decks = [...new Set(cards.map((c) => c.deck))];
  const [plans, setPlans] = useState<Plan[]>([]);
  const [plan, setPlan] = useState<Plan>(() => blank(pkg.id));
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  useEffect(() => {
    api.plans(pkg.id).then((list) => {
      setPlans(list);
      if (list[0]) setPlan(list[0]);
    }, (e) => setFailure(e.message));
  }, [pkg.id]);

  const saved = plans.some((p) => p.id === plan.id);
  const groupCount = (id: string) => plan.groups.find((g) => g.unitDefId === id)?.count ?? 0;
  const cardCount = (id: string) => plan.cards.find((c) => c.cardDefId === id)?.count ?? 0;
  // 用函数式更新：连点几下时每次都基于最新的方案累加。
  const addGroup = (unitDefId: string, d: number) =>
    setPlan((p) => {
      const n = Math.max(0, (p.groups.find((g) => g.unitDefId === unitDefId)?.count ?? 0) + d);
      const rest = p.groups.filter((g) => g.unitDefId !== unitDefId);
      return { ...p, groups: n ? [...rest, { unitDefId, count: n }] : rest };
    });
  const addCard = (cardDefId: string, d: number) =>
    setPlan((p) => {
      const n = Math.max(0, (p.cards.find((c) => c.cardDefId === cardDefId)?.count ?? 0) + d);
      const rest = p.cards.filter((c) => c.cardDefId !== cardDefId);
      return { ...p, cards: n ? [...rest, { cardDefId, count: n }] : rest };
    });
  const totalGroups = plan.groups.reduce((a, g) => a + g.count, 0);
  const totalCards = plan.cards.reduce((a, c) => a + c.count, 0);
  const cost =
    plan.groups.reduce((a, g) => a + g.count * (units.find((u) => u.id === g.unitDefId)?.cost ?? 0), 0) +
    plan.cards.reduce((a, c) => a + c.count * (cards.find((d) => d.id === c.cardDefId)?.cost ?? 0), 0);
  const empty = totalGroups + totalCards === 0;

  // busy 要等重渲染才禁用按钮，连点时第二下可能已经进来；用 ref 当场挡住。
  const lock = useRef(false);
  const guard = async (f: () => Promise<void>) => {
    if (lock.current) return;
    lock.current = true;
    setBusy(true);
    setFailure(null);
    try {
      await f();
    } catch (e) {
      setFailure(e instanceof Error ? e.message : String(e));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  };
  const save = async () => {
    const stored = await api.savePlan({ ...plan, name: plan.name.trim() || "开局方案" });
    setPlans((list) => [...list.filter((p) => p.id !== stored.id), stored]);
    setPlan(stored);
    return stored;
  };
  const apply = () =>
    guard(async () => {
      const stored = await save();
      // 载入只把卡按方案顺序放进牌库，紧接着洗一次。
      if (!(await run({ type: "plan.apply", planId: stored.id }))) return;
      if (totalCards > 0) await run({ type: "card.shuffle", zoneId: deckId });
      onClose();
    });
  const remove = () => {
    if (!confirm(`删除方案「${plan.name}」？`)) return;
    void guard(async () => {
      await api.deletePlan(plan.id);
      const rest = plans.filter((p) => p.id !== plan.id);
      setPlans(rest);
      setPlan(rest[0] ?? blank(pkg.id));
    });
  };

  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className={`deck-builder ${seat}`} onClick={(e) => e.stopPropagation()}>
        <header className="pb-head">
          {plans.map((p) => (
            <button key={p.id} className={p.id === plan.id ? "pb-tab on" : "pb-tab"} onClick={() => setPlan(p)}>
              {p.name}
            </button>
          ))}
          <button className={saved ? "pb-tab ghost" : "pb-tab ghost on"} onClick={() => setPlan(blank(pkg.id))}>
            + 新方案
          </button>
        </header>
        <div className="db-body">
          <input className="pb-name" value={plan.name} maxLength={30} onChange={(e) => setPlan({ ...plan, name: e.target.value })} />
          {units.length > 0 && (
            <ul className="pb-units">
              {units.map((u) => {
                const n = groupCount(u.id);
                return (
                  <li key={u.id} className={n ? `pb-unit ${seat} picked` : `pb-unit ${seat}`} onClick={() => addGroup(u.id, 1)}>
                    <span className="pb-art">{u.image ? <img src={assetUrl(u.image)} alt="" /> : u.name.slice(0, 1)}</span>
                    <span className="pb-unit-name">{u.name}</span>
                    <span className="unit-cost">{u.cost}</span>
                    {n > 0 && (
                      <button
                        className="db-count"
                        title="减一组"
                        onClick={(e) => {
                          e.stopPropagation();
                          addGroup(u.id, -1);
                        }}
                      >
                        {n}
                      </button>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
          {decks.map((d) => (
            <section key={d}>
              {decks.length > 1 && <h4>{d}</h4>}
              <ul className="db-grid">
                {cards
                  .filter((c) => c.deck === d)
                  .map((c) => {
                    const n = cardCount(c.id);
                    return (
                      <li key={c.id} className={n ? `mini-card ${seat} picked` : `mini-card ${seat}`} onClick={() => addCard(c.id, 1)}>
                        <CardFace def={c} />
                        {n > 0 && (
                          <button
                            className="db-count"
                            title="减一张"
                            onClick={(e) => {
                              e.stopPropagation();
                              addCard(c.id, -1);
                            }}
                          >
                            {n}
                          </button>
                        )}
                      </li>
                    );
                  })}
              </ul>
            </section>
          ))}
        </div>
        <footer>
          <span>
            <b>{totalGroups}</b> 组 · <b>{totalCards}</b> 张 · 费用 <b>{cost}</b>
          </span>
          {failure && <span className="error">{failure}</span>}
          <span className="spacer" />
          {saved && (
            <button className="ghost" disabled={busy} onClick={remove}>
              删除
            </button>
          )}
          <button disabled={busy || empty} onClick={() => void guard(async () => void (await save()))}>
            保存
          </button>
          <button className="primary" disabled={busy || empty} onClick={() => void apply()}>
            放到桌面
          </button>
        </footer>
      </div>
    </div>
  );
}
