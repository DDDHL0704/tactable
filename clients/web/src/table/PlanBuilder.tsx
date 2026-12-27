import { useEffect, useRef, useState } from "react";
import { api, assetUrl } from "../api/rest";
import type { CardDef, ContentPackage, Op, Plan, Seat, UnitDef, Zone } from "../api/types";
import { newId } from "../ids";
import { finger } from "../ui/finger";
import { CardFace, CardPeek } from "./CardArea";
import { origName, zhName } from "./labels";
import { useUnitPeek } from "./Peek";

/** 返回操作是否成功：载入失败时不洗牌、不关窗。 */
type Run = (op: Op) => Promise<boolean>;
/** 方案放到桌面后的收尾：洗牌库，或从牌库顶抽 count 张到场上。 */
type Step = { to: "deck" | "play"; count: number };

const blank = (packageId: string): Plan => ({ id: newId(), name: "开局方案", packageId, groups: [], cards: [] });

/**
 * 本方能用的单位。战役按座位分工：没标 side 的，或者 side 和座位一致的。遭遇战（#1126）两边都能选任意阵营，不看 side，
 * 一支军队能不能混编由服务器开场时按 faction 检查，前端不另加规则。
 * 单位填了 mode（#273）就只按它：和房间模式对得上才列，服务器建组和载入方案也按这个校验。
 * 没填 mode 的旧内容，遭遇战再去掉看着像战役专用的单位：内容包里同一个英雄常另有遭遇战版，名字一样、点数不同，混在一起首玩容易拿错。
 * - 故事书英雄职业牌堆指向的单位；
 * - 点数为 0 的单位：战役英雄和战役专用角色不花点数，遭遇战单位都有点数。整包都没标点数（比如只写了剧本的小包）时不按这条筛。
 */
export function rosterFor(pkg: ContentPackage, seat: Seat, campaign: boolean) {
  const mode = campaign ? "campaign" : "skirmish";
  const own = pkg.units.filter((u) => (!campaign || !u.side || u.side === seat) && (!u.mode || u.mode === mode));
  if (campaign) return own;
  const heroes = new Set((pkg.storybooks ?? []).flatMap((b) => b.preparation?.decks ?? []).flatMap((d) => (d.kind === "heroClass" && d.unitDefId ? [d.unitDefId] : [])));
  const priced = pkg.units.some((u) => u.cost > 0);
  return own.filter((u) => u.mode === "skirmish" || (!heroes.has(u.id) && !(priced && !(u.cost > 0))));
}

/**
 * 方案里找不到部署组可附的附属升级牌（#1054）。每张要附到一个符合条件的不同部署组，条件和服务器一致：
 * 单位有部署牌、是专属牌要求的单位、unique 和 massive 相等、tagsAny 命中一项特性。
 * 逐张找组，组已被占就试着把先附的那张挪到别的组，所以先选的通用牌不会挤掉专属牌的唯一位置。
 * 可选组少的牌先找，一样少的再看整个名单里能附的单位少不少（专属牌只有一个）：
 * 两张牌抢一个组时，报出来的是另有选择的那张，加一组合适的单位就能解决。
 * 只是组军时的提示：自由开场还能在桌上加组，最终以服务器开场时的检查为准。
 */
function unattached(plan: Plan, defOf: Map<string, CardDef>, units: UnitDef[]): CardDef[] {
  const groups = plan.groups.flatMap((g) => {
    const u = units.find((x) => x.id === g.unitDefId);
    return u ? Array<UnitDef>(g.count).fill(u) : [];
  });
  const fits = (d: CardDef, u: UnitDef) => {
    const up = d.skirmishUpgrade!;
    const a = up.attachment!;
    return (
      u.hasDeploymentCard !== false &&
      (!up.requiredUnitId || up.requiredUnitId === u.id) &&
      (a.unique == null || a.unique === Boolean(u.unique)) &&
      (a.massive == null || a.massive === Boolean(u.massive)) &&
      (!a.tagsAny || a.tagsAny.some((t) => u.tags?.includes(t)))
    );
  };
  const choices = (d: CardDef) => groups.filter((u) => fits(d, u)).length;
  const reach = (d: CardDef) => units.filter((u) => fits(d, u)).length;
  const slots = plan.cards
    .flatMap((c) => {
      const d = defOf.get(c.cardDefId);
      return d?.skirmishUpgrade?.attachment ? Array<CardDef>(c.count).fill(d) : [];
    })
    .sort((a, b) => choices(a) - choices(b) || reach(a) - reach(b));
  const holder = new Map<number, number>(); // 组的序号 → 附在上面的牌的序号
  const place = (s: number, seen: Set<number>): boolean =>
    groups.some((u, g) => {
      if (seen.has(g) || !fits(slots[s], u)) return false;
      seen.add(g);
      const prior = holder.get(g);
      if (prior !== undefined && !place(prior, seen)) return false;
      holder.set(g, s);
      return true;
    });
  return slots.filter((_, s) => !place(s, new Set()));
}

/**
 * 部署牌阵营的中文名。内容包没有单独的阵营名表，从遭遇战升级牌取：升级牌堆叫“……·名字”，牌上的 faction 就是这个阵营，
 * 不带 faction 的那堆是无阵营单位。取不到就用阵营编号。键用空串表示无阵营。
 */
function factionLabels(cards: CardDef[]) {
  const names = new Map<string, string>();
  for (const c of cards) {
    const tail = c.skirmishUpgrade && c.deck.includes("·") ? c.deck.split("·").pop()!.trim() : "";
    const key = c.skirmishUpgrade?.faction ?? "";
    if (tail && !names.has(key)) names.set(key, tail);
  }
  return (key: string) => names.get(key) ?? (key || "其他");
}

/**
 * 升级牌的组军名单（#1074）：每张带 allowedArmyUnitIds 的升级牌都要满足，几张就取交集；一张都没有是 null（不限）。
 * 标准开场时服务器按同样的口径查本方全部部署组（同伴和升级牌不算）。
 */
export function armyList(upgrades: (CardDef | undefined)[]): Set<string> | null {
  const lists = upgrades.flatMap((d) => (d?.skirmishUpgrade?.allowedArmyUnitIds ? [d.skirmishUpgrade.allowedArmyUnitIds] : []));
  return lists.length ? new Set(lists[0].filter((id) => lists.every((l) => l.includes(id)))) : null;
}

/**
 * 开局方案：挑部署组和卡牌，存成方案（只有自己看得到），放到桌面时由服务器一次载入，
 * 一次撤销就能整批撤掉。点单位或卡加一份，点右上角的数字减一份。
 * 卡有两种放法：洗进牌库（遭遇战的指令卡），或者直接摆到场上（战役的职业卡、物品）。
 * 战役内容包一方就有几十个牌堆、几百张卡，所以牌堆多于一个时左边列牌堆，一次只看一个。
 */
export function PlanBuilder(p: {
  pkg: ContentPackage;
  seat: Seat;
  deck: Zone;
  play: Zone | null;
  campaign: boolean;
  /** 遭遇战标准开场的组军期：载入方案换掉桌上原来的部署组和牌，不往上叠。 */
  replace?: boolean;
  run: Run;
  onClose: () => void;
}) {
  const { pkg, seat, deck, play, run, onClose } = p;
  // 按费用从低到高排：战役里英雄不花费用，排在最前面；同费用按显示的名字排（有中文按拼音）。
  const units = rosterFor(pkg, seat, p.campaign).sort((a, b) => a.cost - b.cost || zhName(a).localeCompare(zhName(b), "zh-Hans-CN"));
  // 卡牌的 side 也只在战役里按座位筛；遭遇战的指令牌和升级牌两边都能用（#1126）。
  const cards = pkg.cards.filter((c) => !p.campaign || !c.side || c.side === seat);
  // 遭遇战只用得上指令牌和升级牌：战役包里几十个战役牌堆不列，指令牌排最前、默认打开。包里两样都没有时照旧全列。
  const kept = p.campaign ? [] : cards.filter((c) => c.deck === "command" || c.skirmishUpgrade).map((c) => c.deck);
  const decks = [...new Set(kept.length ? kept : cards.map((c) => c.deck))].sort(
    (a, b) => Number(b === "command") - Number(a === "command") || a.localeCompare(b, "zh-Hans-CN", { numeric: true }),
  );
  const unitPeek = useUnitPeek();
  const [deckOpen, setDeckOpen] = useState(decks[0] ?? "");
  // 按牌名找（ZS-043）：填了就在列出的牌堆里一起找，点牌堆回到只看那一堆。
  const [query, setQuery] = useState("");
  const [peek, setPeek] = useState<{ def: CardDef; rect: DOMRect } | null>(null);
  // 换牌堆、改找牌的字都会换掉列表。原来那张牌撤走时等不到鼠标移出，放大图要自己收，不然会挡住找牌框。
  const browse = (d: string, q: string) => {
    setDeckOpen(d);
    setQuery(q);
    setPeek(null);
  };
  // 列表换了以后，别的牌可能正好落到没动的指针下面，浏览器也报移入：记下位置，指针真动了才放大。
  const pointer = useRef("");
  const shut = () => {
    setPeek(null);
    // 手指点回原来的位置也要能再弹（RE-019）。鼠标不清，不然它停着不动时列表换了又会弹出来。
    if (finger.touching()) pointer.current = "";
  };
  const [plans, setPlans] = useState<Plan[]>([]);
  const [first] = useState(() => blank(pkg.id));
  const [plan, setPlan] = useState<Plan>(first);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  // 方案已经放到桌面、只差洗牌或抽到场上时某一步失败了：记下还差哪几步，重试从失败的那步接着做。
  // 再载入一遍方案会把部署组和卡重复放一份（界面检查第 24 条）。
  const [rest, setRest] = useState<Step[] | null>(null);

  useEffect(() => {
    api.plans(pkg.id).then((list) => {
      setPlans(list);
      // 列表回来前已经动手选了的，留着他选的（ZS-037）。每次改动都换新对象，还是同一个就是没动过。
      setPlan((p) => (p === first && list[0] ? list[0] : p));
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
  const deckOf = new Map(cards.map((c) => [c.id, c.deck]));
  const pickedIn = (d: string) => plan.cards.reduce((a, c) => a + (deckOf.get(c.cardDefId) === d ? c.count : 0), 0);
  const totalGroups = plan.groups.reduce((a, g) => a + g.count, 0);
  const totalCards = plan.cards.reduce((a, c) => a + c.count, 0);
  // 军队点和卡牌点分开算：遭遇战军队有 40 点上限，指令卡另有自己的点数，加在一起就看不出军队超没超。
  const armyCost = plan.groups.reduce((a, g) => a + g.count * (units.find((u) => u.id === g.unitDefId)?.cost ?? 0), 0);
  const cardCost = plan.cards.reduce((a, c) => a + c.count * (cards.find((d) => d.id === c.cardDefId)?.cost ?? 0), 0);
  const empty = totalGroups + totalCards === 0;
  // 遭遇战（#989）：升级牌开场正面放在场上区，费用和部署组一起算 40 点；指令牌 15 张进牌库，预算 15 点加升级牌的加值。
  const skirmish = !p.campaign;
  const defOf = new Map(cards.map((c) => [c.id, c]));
  const picked = (f: (d: CardDef) => boolean) => plan.cards.filter((c) => { const d = defOf.get(c.cardDefId); return d ? f(d) : false; });
  const upgrades = skirmish ? picked((d) => Boolean(d.skirmishUpgrade)) : [];
  const upgradeCount = upgrades.reduce((a, c) => a + c.count, 0);
  const sum = (list: Plan["cards"], f: (d: CardDef) => number) => list.reduce((a, c) => a + c.count * f(defOf.get(c.cardDefId)!), 0);
  const commands = skirmish ? picked((d) => d.deck === "command") : [];
  const commandCount = commands.reduce((a, c) => a + c.count, 0);
  const commandBudget = 15 + sum(upgrades, (d) => d.skirmishUpgrade?.commandCostBonus ?? 0);
  const unfit = skirmish ? [...new Set(unattached(plan, defOf, units).map(zhName))] : [];
  // 组军名单（#1074）：单位列表只留名单里的；已经选了、不在名单里的照样列出（好减掉），框成红色，底栏点名。
  const allowed = skirmish ? armyList(upgrades.map((c) => defOf.get(c.cardDefId))) : null;
  const outside = (id: string) => Boolean(allowed && !allowed.has(id));
  const shown = units.filter((u) => !outside(u.id) || groupCount(u.id) > 0);
  const offList = shown.filter((u) => outside(u.id)).map(zhName);
  // 遭遇战名单按阵营分页，一次看一个阵营：本座位常用的阵营（单位 side 和座位一致）排前，无阵营的排最后。
  // 默认打开方案里组数最多的阵营，没选过就是排第一的。只是换着看，已选的组照样算在底栏里，别的阵营也随时能点过去混编。
  const factionOf = (u: UnitDef) => u.faction ?? "";
  const factionName = factionLabels(cards);
  const homeCount = (f: string) => units.filter((u) => factionOf(u) === f && u.side === seat).length;
  const factions = skirmish
    ? [...new Set(shown.map(factionOf))].sort((a, b) => Number(!a) - Number(!b) || homeCount(b) - homeCount(a) || factionName(a).localeCompare(factionName(b), "zh-Hans-CN"))
    : [];
  const pickedOf = (f: string) =>
    plan.groups.reduce((a, g) => {
      const u = units.find((x) => x.id === g.unitDefId);
      return a + (u && factionOf(u) === f ? g.count : 0);
    }, 0);
  const [factionPick, setFactionPick] = useState<string | null>(null);
  useEffect(() => setFactionPick(null), [plan.id]);
  const mostPicked = [...factions].sort((a, b) => pickedOf(b) - pickedOf(a))[0];
  const factionOpen = factions.length < 2 ? null : factionPick !== null && factions.includes(factionPick) ? factionPick : mostPicked;
  const listed = factionOpen === null ? shown : shown.filter((u) => factionOf(u) === factionOpen);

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
  const save = async (base = plan) => {
    const stored = await api.savePlan({ ...base, name: base.name.trim() || "开局方案" });
    setPlans((list) => [...list.filter((p) => p.id !== stored.id), stored]);
    // 保存途中又改了、或者换去看别的方案，就不动他手上的这份；编号没变，再点保存还是存到同一份。
    setPlan((p) => (p === plan ? stored : p));
    return stored;
  };
  // 载入总是把卡按方案顺序追加到牌库底。洗进牌库就紧接着洗一次；
  // 摆到场上就从牌库顶抽同样张数到场上，所以要求载入前牌库是空的，否则会抽到原来的牌。
  const finish = async (steps: Step[]) => {
    for (const [i, step] of steps.entries()) {
      const ok =
        step.to === "deck"
          ? await run({ type: "card.shuffle", zoneId: deck.id })
          : !play || (await run({ type: "card.draw", fromZoneId: deck.id, toZoneId: play.id, count: step.count }));
      if (ok) continue;
      setRest(steps.slice(i));
      return setFailure(step.to === "deck" ? "方案已放到桌面，洗牌没成功" : "方案已放到桌面，抽到场上没成功");
    }
    onClose();
  };
  const apply = (to: "deck" | "play") =>
    guard(async () => {
      // 遭遇战的升级牌排在最前：载入后在牌库最上面，先抽这几张到场上，剩下的指令牌再洗。
      const ordered = upgradeCount > 0 ? { ...plan, cards: [...upgrades, ...plan.cards.filter((c) => !upgrades.includes(c))] } : plan;
      const stored = await save(ordered);
      if (!(await run({ type: "plan.apply", planId: stored.id }))) return setFailure("没能放到桌面，方案已保存");
      if (totalCards === 0) return onClose();
      const steps: Step[] = upgradeCount > 0 ? [{ to: "play", count: upgradeCount }, { to: "deck", count: 0 }] : [{ to, count: totalCards }];
      await finish(steps);
    });
  // 牌库里剩着旧牌时，从牌库顶抽到的不是刚载入的；组军期载入会先清掉旧牌，不用管。
  const stale = deck.count > 0 && !p.replace;
  const canPlay = play !== null && deck.count === 0;
  const remove = () => {
    if (!confirm(`删除方案「${plan.name}」？`)) return;
    void guard(async () => {
      await api.deletePlan(plan.id);
      const rest = plans.filter((p) => p.id !== plan.id);
      setPlans(rest);
      setPlan(rest[0] ?? blank(pkg.id));
    });
  };

  const find = query.trim().toLowerCase();
  const found = find ? cards.filter((c) => decks.includes(c.deck) && `${zhName(c)}\n${c.name}`.toLowerCase().includes(find)) : [];
  const cardGrid = (list: CardDef[]) => (
    <ul className="db-grid">
      {list.map((c) => {
        const n = cardCount(c.id);
        return (
          <li
            key={c.id}
            className={n ? `mini-card ${seat} picked` : `mini-card ${seat}`}
            onClick={() => addCard(c.id, 1)}
            onMouseMove={(e) => {
              const at = `${e.clientX},${e.clientY}`;
              if (at === pointer.current) return;
              pointer.current = at;
              if (peek?.def !== c) setPeek({ def: c, rect: e.currentTarget.getBoundingClientRect() });
            }}
            onMouseLeave={shut}
          >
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
  );

  const nameBox = (
    <input key={plan.id || "new"} className="pb-name" aria-label="方案名" value={plan.name} maxLength={30} onChange={(e) => setPlan({ ...plan, name: e.target.value })} />
  );
  // 已选的部署组排成一条，跟着底栏：名单分了阵营，不排出来就看不到别的阵营里选了谁。点一下减一组。
  const army = units.filter((u) => groupCount(u.id) > 0);

  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className={decks.length > 1 ? `deck-builder plan-builder wide ${seat}` : `deck-builder plan-builder ${seat}`} onClick={(e) => e.stopPropagation()}>
        <header className="pb-head">
          {/* 正在改的这份，标签本身就是改名框，下面不再另放一个写着同样名字的框。 */}
          {plans.map((p) =>
            p.id === plan.id ? (
              nameBox
            ) : (
              <button key={p.id} className="pb-tab" onClick={() => setPlan(p)}>
                {p.name}
              </button>
            ),
          )}
          {saved ? (
            <button className="pb-tab ghost" onClick={() => setPlan(blank(pkg.id))}>
              + 新方案
            </button>
          ) : (
            nameBox
          )}
        </header>
        <div className="db-body">
          {factionOpen !== null && (
            <nav className="pb-factions">
              {factions.map((f) => {
                const n = pickedOf(f);
                return (
                  <button key={f} className={f === factionOpen ? "on" : ""} onClick={() => setFactionPick(f)}>
                    <span>{factionName(f)}</span>
                    {n > 0 && <b>{n}</b>}
                  </button>
                );
              })}
            </nav>
          )}
          {listed.length > 0 && (
            <ul className="pb-units">
              {listed.map((u) => {
                const n = groupCount(u.id);
                return (
                  <li
                    key={u.id}
                    className={`pb-unit ${seat}${n ? " picked" : ""}${outside(u.id) ? " outside" : ""}`}
                    onClick={() => addGroup(u.id, 1)}
                    {...unitPeek.bind(u, seat)}
                  >
                    <span className="pb-art">{u.image ? <img src={assetUrl(u.image)} alt="" loading="lazy" /> : zhName(u).slice(0, 1)}</span>
                    <span className="pb-unit-name" title={origName(u) ?? u.name}>
                      {zhName(u)}
                    </span>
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
          {decks.length > 1 ? (
            <div className="pb-cards">
              <div className="pb-side">
                <input type="search" aria-label="按牌名找" placeholder="牌名" value={query} onChange={(e) => browse(deckOpen, e.target.value)} />
                <nav className="pb-decks">
                  {decks.map((d) => {
                    const n = pickedIn(d);
                    return (
                      <button key={d} className={!find && d === deckOpen ? "on" : ""} onClick={() => browse(d, "")}>
                        <span>{d === "command" ? "指令牌" : d}</span>
                        {n > 0 && <b>{n}</b>}
                      </button>
                    );
                  })}
                </nav>
              </div>
              {find && found.length === 0 ? <p className="muted">没有这个名字的牌</p> : cardGrid(find ? found : cards.filter((c) => c.deck === deckOpen))}
            </div>
          ) : (
            decks.map((d) => <section key={d}>{cardGrid(cards.filter((c) => c.deck === d))}</section>)
          )}
        </div>
        {army.length > 0 && (
          <ul className="pb-army">
            {army.map((u) => {
              const n = groupCount(u.id);
              const peekOf = unitPeek.bind(u, seat);
              return (
                <li key={u.id}>
                  <button
                    aria-label={`减一组 ${zhName(u)}`}
                    {...peekOf}
                    onClick={() => {
                      addGroup(u.id, -1);
                      // 减到没有时这个按钮就撤掉了，等不到鼠标移出，放大图要自己收。
                      if (n === 1) peekOf.onMouseLeave?.();
                    }}
                  >
                    <span className="pb-art">{u.image ? <img src={assetUrl(u.image)} alt="" /> : zhName(u).slice(0, 1)}</span>
                    <span className="unit-cost">{u.cost}</span>
                    {n > 1 && <b>×{n}</b>}
                  </button>
                </li>
              );
            })}
          </ul>
        )}
        <footer>
          {skirmish ? (
            <span className="pb-sum">
              <span className={armyCost + sum(upgrades, (d) => d.cost ?? 0) > 40 ? "over" : undefined}>
                军队 <b>{totalGroups}</b> 组{upgradeCount > 0 && <> + 升级 <b>{upgradeCount}</b> 张</>} <b>{armyCost + sum(upgrades, (d) => d.cost ?? 0)}</b>/40 点
              </span>
              <span className={commandCount !== 15 || sum(commands, (d) => d.cost ?? 0) > commandBudget ? "over" : undefined}>
                指令牌 <b>{commandCount}</b>/15 张 <b>{sum(commands, (d) => d.cost ?? 0)}</b>/{commandBudget} 点
              </span>
              {unfit.length > 0 && <span className="over pb-warn">{unfit.map((n) => `「${n}」`).join("")}没有可附的部署组</span>}
              {offList.length > 0 && <span className="over pb-warn">{offList.map((n) => `「${n}」`).join("")}不在升级牌的组军名单里</span>}
            </span>
          ) : (
            <span className="pb-sum">
              <span>
                军队 <b>{totalGroups}</b> 组 <b>{armyCost}</b> 点
              </span>
              <span>
                卡牌 <b>{totalCards}</b> 张 <b>{cardCost}</b> 点
              </span>
            </span>
          )}
          {failure && <span className="error">{failure}</span>}
          <span className="spacer" />
          {rest ? (
            <button className="primary" disabled={busy} onClick={() => void guard(() => finish(rest))}>
              {rest[0].to === "deck" ? "重试洗牌" : "重试抽到场上"}
            </button>
          ) : (
            <>
              {saved && (
                <button className="ghost" disabled={busy} onClick={remove}>
                  删除
                </button>
              )}
              <button disabled={busy || empty} onClick={() => void guard(async () => void (await save()))}>
                保存
              </button>
              {totalCards === 0 || skirmish ? (
                // 遭遇战一个按钮：升级牌抽到场上、指令牌洗进牌库；有升级牌时要从空牌库开始，才抽得到它们。
                <button
                  className="primary"
                  disabled={busy || empty || (upgradeCount > 0 && stale)}
                  title={upgradeCount > 0 && stale ? "牌库里还有牌" : undefined}
                  onClick={() => void apply("deck")}
                >
                  放到桌面
                </button>
              ) : (
                <>
                  <button disabled={busy} onClick={() => void apply("deck")}>
                    洗进牌库
                  </button>
                  <button className="primary" disabled={busy || !canPlay} title={canPlay ? undefined : "牌库里还有牌"} onClick={() => void apply("play")}>
                    摆到场上
                  </button>
                </>
              )}
            </>
          )}
        </footer>
        {peek && <CardPeek def={peek.def} rect={peek.rect} seat={seat} onClose={shut} />}
        {unitPeek.layer}
      </div>
    </div>
  );
}
