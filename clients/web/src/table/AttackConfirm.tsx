import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import type { AttackPreview, AttackPreviewRequest, AttackTarget, Measure, MeasureTarget } from "../api/types";
import { IconMelee, IconRanged } from "../ui/icons";
import { BridgeCard, BridgeFrame, Key, Readout } from "./BridgeStage";
import { aimCells, assumedText, attackIds, blockParts, canPickDie, cellKey, type Combatant, combatant, damageBars, defenseIds, diceRule, extras, hitOdds, hitText, keptPicks, leftAfter, type Lookup, mean, nearestCell, percent, printedDice, reachText, spelled, surgeHurts, uncounted, unquoted } from "./attackPlan";
import { TERMS, zhName } from "./labels";
import type { Skin } from "./skin";
import { BlockFrom, covered, Extras, LifeBar, PickDie, PoolDie, Portrait, StageRow, useDuelKeys } from "./stageParts";
import { SurgeIcon } from "./UnitStats";
import { Word } from "./Words";

type Cell = { x: number; y: number };

/** 点“攻击”时定下来的几样；没有要选的就不带。 */
export type AttackOrder = { weaponCardId?: string; cell?: Cell; attackDice?: string[] };

export type AttackConfirmProps = {
  look: Lookup;
  attackerId: string;
  target: AttackTarget;
  /** 在地图上点中的那一格，大型目标用它做默认。 */
  clicked?: Cell;
  /** 服务器已经定下瞄准哪一格（效果引出的攻击先问过了）：按它说的问，不摆格子给人换。null 是定下了、没说是哪一格。 */
  settled?: Cell | null;
  /** 能换的武器；reach 为假是打不到这个目标。只有一件或者没有武器牌时是空的。 */
  weapons: { id: string; label: string; reach: boolean }[];
  weaponId: string | null;
  onWeapon: (id: string) => void;
  queryPreview: (r: AttackPreviewRequest) => Promise<AttackPreview | null>;
  queryMeasure: (from: MeasureTarget, to: MeasureTarget) => Promise<Measure>;
  /** 上一次点“攻击”没成功的原因。 */
  error: string | null;
  onAttack: (order: AttackOrder) => Promise<boolean>;
  /** 不打了，回到选目标；没有退路（效果规定必须打）时不给。 */
  onBack?: () => void;
  backLabel?: string;
  /** 效果问的话：“某能力：反击当前攻击者？” */
  ask?: string;
  /** 退一步就收不回来（跳过反击）：只认那个键，点旁边、按 Esc 不算。 */
  firm?: boolean;
  /** 瞄准的那一格看过去的线，换了格跟着换；看不见、量不出来是 null。 */
  onRay: (lines: Measure["losLines"]) => void;
  /** 指着给格挡的守卫：地图上哪几枚亮起来。 */
  onGuard: (figureIds: string[] | null) => void;
  skin?: Skin | null;
};

/** 刚弹出来这么久之内不收点击：双击棋子的第二下常常正好落在“攻击”上。 */
const SETTLE = 250;

/**
 * 攻击确认：点了目标先停在这里，看清打不打得中、大概打多少，点“攻击”才提交，在那之前不花行动。
 * 数字都来自服务器的攻击预览。预览拿不到时只摆印着的骰子、距离和双方，不自己估算。
 */
export function AttackConfirm(p: AttackConfirmProps) {
  const { look, target } = p;
  const { view, pkg } = look;
  const attacker = view.figures.find((f) => f.id === p.attackerId);
  const me = combatant({ kind: "figure", id: p.attackerId }, look);
  const foe = combatant(target, look);

  // 大型目标：每个占格量一次距离和视线，默认瞄准看得见的最近一格，玩家可以换。
  const fixed = p.settled !== undefined;
  const cells = useMemo(() => (fixed ? [] : aimCells(target, view)), [fixed, target, view]);
  const order = view.viewOrder ?? view.seq;
  // 预览拿不到时自己量一次距离。
  const [lost, setLost] = useState(false);
  const spots = useMemo(() => (cells.length ? cells : lost ? standingOn(target, view) : []), [cells, lost, target, view]);
  const measured = useCells(spots, p.attackerId, p.queryMeasure, order);
  const [chosen, setChosen] = useState<Cell | null>(null);
  const cell = cells.length ? (chosen ?? nearestCell(cells, measured, p.clicked)) : (p.settled ?? undefined);

  // 地图上的线画到预览真正瞄准的那一格。默认格要等量完才定，这之前先不画；大型目标没说定是哪一格的、打门的，都不画。
  const aimed = cells.length ? (measured.size || chosen ? cell : undefined) : (cell ?? (aimCells(target, view).length ? undefined : standingOn(target, view)[0]));
  useEffect(() => {
    if (!aimed) return;
    let on = true;
    p.queryMeasure({ figureId: p.attackerId }, target.kind === "figure" && !cell ? { figureId: target.id } : aimed).then((m) => on && p.onRay(m.los ? m.losLines : null), () => {});
    return () => {
      on = false;
      p.onRay(null);
    };
  }, [p.attackerId, target.id, aimed && cellKey(aimed), order]);

  const printed = attacker ? printedDice(attacker, target, p.weaponId, look) : null;
  const base: AttackPreviewRequest = {
    attackerFigureId: p.attackerId,
    target: { kind: target.kind, id: target.id },
    ...(p.weaponId ? { weaponCardId: p.weaponId } : {}),
    ...(cell ? { cell } : {}),
  };
  // 先不带骰子问一次：要不要自己挑、按什么上限挑，都听这一份的。桌面变了会重问，规则跟着换。
  const first = usePreview(p.queryPreview, base, order);
  const rule = diceRule(first.preview, printed?.diceChoice ?? null);
  // 挑过的只对这件武器、这一格算数，换了就从头挑。
  const asking = JSON.stringify(base);
  const [mine, setMine] = useState<{ asking: string; dice: string[] }>({ asking, dice: [] });
  const picked = rule && mine.asking === asking ? keptPicks(mine.dice, rule, pkg) : [];
  const setPicked = (dice: string[]) => setMine({ asking, dice });
  const ready = !rule || picked.length === rule.count;
  // 挑满了再带着骰子问命中和伤害。
  const full = usePreview(p.queryPreview, rule && ready ? { ...base, attackDice: picked } : null, order);
  const { preview: reply, stale } = rule && ready ? full : first;
  const preview = spelled(reply);
  // 还没有数字：四行先占好位置，数字来了面板不跳。
  const waiting = stale && !preview;
  // 距离、武器、生命第一份里就有，等第二份时不用空着。
  const known = preview ?? spelled(first.preview);
  useEffect(() => setLost(!known && !stale), [known, stale]);

  const spot = cell ?? spots[0];
  const distance = known ? known.distance : ((spot && measured.get(cellKey(spot))?.distance) ?? null);
  const melee = (known?.weapon.type ?? printed?.type) === "melee";
  const attackDice = rule ? [] : attackIds(known, printed);
  const defenseDice = defenseIds(known, printed);
  const odds = ready ? preview?.odds : null;
  const refused = reply && !stale && !reply.canSubmit ? (reply.reason ?? "现在不能这样攻击") : null;
  // 数字还没跟上就先不让打：看着旧的那格点下去，打的却是新的这格。
  const blocked = Boolean(refused) || !ready || stale;

  const opened = useRef(performance.now());
  const [sending, setSending] = useState(false);
  const attack = async () => {
    if (sending || blocked || performance.now() - opened.current < SETTLE) return;
    setSending(true);
    const ok = await p.onAttack({ ...(p.weaponId ? { weaponCardId: p.weaponId } : {}), ...(cell ? { cell } : {}), ...(rule ? { attackDice: picked } : {}) });
    // 成功时面板跟着桌面的变化收起，失败就留在原处，写出原因。
    if (!ok) setSending(false);
  };
  const back = () => {
    if (!sending && performance.now() - opened.current >= SETTLE) p.onBack?.();
  };

  const panel = useRef<HTMLElement>(null);
  const go = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    const before = document.activeElement;
    if (!covered(panel.current)) panel.current?.focus({ preventScroll: true });
    return () => {
      if (before instanceof HTMLElement && before.isConnected) before.focus({ preventScroll: true });
    };
  }, []);
  // 主按钮等数字来了才按得动，按得动了再把焦点给它；正在别处挑骰子、换武器时不抢。
  useEffect(() => {
    const at = document.activeElement;
    if (!blocked && (at === panel.current || at === document.body)) go.current?.focus({ preventScroll: true });
  }, [blocked]);
  const leave = () => !p.firm && back();
  useDuelKeys(panel, go, { enter: () => void attack(), escape: leave });

  if (!attacker || !me || !foe) return null;
  const only = p.weapons.length > 1 ? null : (known?.weapon.name ?? p.weapons[0]?.label ?? null);
  const health = known?.targetHealth ?? foe;
  const bars = odds ? damageBars(odds.damage, health.left) : [];
  const tallest = Math.max(...bars.map((b) => b.p), 0.01);
  const die = (id: string) => pkg.dice.find((d) => d.id === id);
  const slots = rule ? { count: rule.count, picked, onDrop: (i: number) => setPicked(picked.filter((_, n) => n !== i)) } : undefined;
  const blocks = preview ? blockParts(preview.modifiers, target, look) : [];
  const [given, taken] = preview ? [extras("attack", preview), extras("defense", preview, blocks)] : [[], []];
  const palette = rule && (
    <span className="duel-picks">
      {Object.keys(rule.limits).map((id) => (
        <PickDie key={id} def={die(id)} label={`加一颗${die(id) ? zhName(die(id)!) : "骰子"}`} disabled={!canPickDie(id, picked, rule, pkg)} onClick={() => setPicked([...picked, id])} />
      ))}
    </span>
  );
  const aim = cells.length > 0 && <AimGrid cells={cells} measured={measured} at={cell} onPick={setChosen} />;
  const guess = ready && preview ? assumedText(preview.assumed, me.seat) : "";
  const notes = ready && preview && preview.notes.length > 0 && <p className="duel-notes">没算进去：{uncounted(preview.notes)}</p>;
  // 命中、电、伤害、目标四行。
  const figures = (
    <>
      {ready && (waiting || preview || distance !== null) && (
        <StageRow name="命中" value={odds && hitOdds(odds.hit)} tone={odds ? (odds.hit >= 1 - 1e-9 ? "good" : odds.hit <= 1e-9 ? "bad" : undefined) : undefined}>
          {preview ? hitText({ ...preview, odds: odds ?? null }) : distance !== null && `相距 ${distance} 格`}
          {odds && odds.fullDodge > 1e-9 && <p>对方有 {percent(odds.fullDodge)} 的机会掷出<Word tip={TERMS.大防御}>大防御</Word></p>}
        </StageRow>
      )}
      {ready && waiting && <StageRow name="电" />}
      {ready && preview && (
        <StageRow name="电" value={odds && <About n={mean(odds.surgeMean)} unit="点" />}>
          {preview.surges.length > 0 ? (
            <ul className="duel-surges">
              {preview.surges.map((s, i) => (
                <li key={i}>
                  <i className="s-surge" title={`花 ${s.cost} 点电`}>
                    {Array.from({ length: s.cost }, (_, n) => (
                      <SurgeIcon key={n} />
                    ))}
                  </i>
                  {unquoted(s.label)}
                </li>
              ))}
            </ul>
          ) : (
            "没有能换的效果"
          )}
        </StageRow>
      )}
      {ready && waiting && (
        <StageRow name="伤害">
          <span className="duel-bars" />
        </StageRow>
      )}
      {odds && (
        <StageRow name="伤害" value={<About n={mean(odds.damageMean)} unit="点" />}>
          <p>
            掷出约 {mean(odds.damageRolledMean)}{surgeHurts(preview?.surges ?? [], odds.surgeMean) && "，加上电"}
            {odds.blockMean > 0 && <>，<span className="duel-clause">对方挡掉约 {mean(odds.blockMean)}</span></>}
          </p>
          <ol className={bars.length > 10 ? "duel-bars many" : "duel-bars"} aria-label="每个伤害值的概率">
            {bars.map((b) => (
              <li key={b.from} className={b.kills ? "kills" : b.from === 0 ? "none" : undefined}>
                <span>{b.p > 0 ? percent(b.p).replace("不到 ", "<") : ""}</span>
                <i style={{ height: b.p > 0 ? Math.max(2, Math.round((b.p / tallest) * 36)) : 0 }} />
                <b>{b.more ? `≥${b.from}` : b.from}</b>
              </li>
            ))}
          </ol>
        </StageRow>
      )}
      <StageRow name="目标" value={odds && odds.defeat !== null && <><small>{foe.end}</small>{percent(odds.defeat)}</>}>
        生命 {health.left} / {health.max}
        {odds && health.left > 0 && `，打完平均剩 ${mean(leftAfter(odds.damage, health.left))}`}
        <LifeBar left={health.left} max={health.max} after={odds ? leftAfter(odds.damage, health.left) : undefined} />
      </StageRow>
    </>
  );

  if (p.skin) {
    const say = p.error ?? refused;
    const unknown = "–";
    return (
      <BridgeFrame
        label={`${me.name}攻击${foe.name}`}
        box={panel}
        onLeave={leave}
        left={
          <BridgeCard who={me} gear={p.weapons.length > 1 ? null : (only ?? (melee ? "近战攻击" : "远程攻击"))} dice={(rule ? picked : attackDice).map(die)}>
            {p.weapons.length > 1 && (
              <span className="duel-weapons" role="group" aria-label="武器">
                {p.weapons.map((w) => (
                  <button key={w.id} type="button" className={w.id === p.weaponId ? "on" : undefined} aria-pressed={w.id === p.weaponId} disabled={!w.reach} title={w.reach ? undefined : "打不到这个目标"} onClick={() => p.onWeapon(w.id)}>
                    {w.label}
                  </button>
                ))}
              </span>
            )}
            {rule && <Pool ids={[]} dice={pkg.dice} extra={[]} slots={slots} />}
            {rule && !ready && palette}
          </BridgeCard>
        }
        right={
          <BridgeCard who={{ ...foe, ...health }} foe gear={defenseDice.length ? "防御" : "没有防御骰"} dice={defenseDice.map(die)}>
            {(aim || blocks.length > 0) && (
              <>
                {aim}
                <BlockFrom parts={blocks} onPoint={p.onGuard} />
              </>
            )}
          </BridgeCard>
        }
        screen={
          !rule && !odds && !waiting ? (
            // 拿不到预览（旧服务器、断线），或者这样打不了：只摆要掷的骰子，不估算。
            <div className="bt-dice flat">
              <Pool ids={attackDice} dice={pkg.dice} extra={[]} />
              <Pool foe ids={defenseDice} dice={pkg.dice} extra={[]} />
            </div>
          ) : (
            <Readout
              stale={stale}
              items={[
                { n: odds ? percent(odds.hit).replace("不到 ", "<") : unknown, label: "命中", tone: odds && odds.hit <= 1e-9 ? "bad" : undefined },
                { n: odds ? mean(odds.damageMean) : unknown, label: "平均伤害", tone: odds && odds.damageMean <= 1e-9 ? "dim" : undefined },
                ...(!odds || odds.defeat !== null ? [{ n: odds ? percent(odds.defeat!).replace("不到 ", "<") : unknown, label: { 负伤: "一次打到负伤", 击败: "一次打倒", 摧毁: "一次打坏" }[foe.end], tone: odds && odds.defeat! <= 1e-9 ? ("dim" as const) : undefined }] : []),
              ]}
            />
          )
        }
        how={
          <>
            <div className="bt-pools">
              <Pool ids={rule ? picked : attackDice} dice={pkg.dice} extra={given} />
              <Pool foe ids={defenseDice} dice={pkg.dice} extra={taken} />
            </div>
            <div className={stale ? "duel-rows stale" : "duel-rows"}>{figures}</div>
            {notes}
          </>
        }
        say={
          <>
            {p.ask && <p>{p.ask}</p>}
            <p role="status" className={say ? "bad" : undefined}>
              {say ?? (!ready ? `先在左边挑 ${rule!.count - picked.length} 颗骰子` : preview ? [reachText(preview), guess].filter(Boolean).join("；") : melee ? "近战" : distance !== null && `相距 ${distance} 格`)}
            </p>
          </>
        }
        keys={
          <>
            {p.onBack && (
              <Key onClick={back} disabled={sending}>
                {p.backLabel ?? "换个目标"}
              </Key>
            )}
            <Key tone="fire" className="duel-go" ref={go} onClick={() => void attack()} disabled={blocked || sending}>
              {melee ? "掷骰攻击" : "掷骰开火"}
            </Key>
          </>
        }
      />
    );
  }

  return (
    <div className="modal-backdrop duel-backdrop" onClick={(e) => e.target === e.currentTarget && leave()}>
      <section className="duel" role="dialog" aria-modal="true" aria-label={`${me.name}攻击${foe.name}`} tabIndex={-1} ref={panel}>
        <div className="duel-body">
          {p.ask && <p>{p.ask}</p>}
          <div className="duel-sides">
            <Side who={me}>
              {p.weapons.length > 1 ? (
                <span className="duel-weapons" role="group" aria-label="武器">
                  {p.weapons.map((w) => (
                    <button key={w.id} type="button" className={w.id === p.weaponId ? "on" : undefined} aria-pressed={w.id === p.weaponId} disabled={!w.reach} title={w.reach ? undefined : "打不到这个目标"} onClick={() => p.onWeapon(w.id)}>
                      {w.label}
                    </button>
                  ))}
                </span>
              ) : (
                <span className="duel-with">{only ?? (melee ? "近战攻击" : "远程攻击")}</span>
              )}
            </Side>
            <span className="duel-mid">
              {melee ? <IconMelee size={22} /> : <IconRanged size={22} />}
              <b>{melee ? "近战" : distance === null ? "远程" : `${distance} 格`}</b>
            </span>
            <Side who={foe} foe />
            <Pool ids={attackDice} dice={pkg.dice} extra={given} slots={slots} />
            <Pool foe ids={defenseDice} dice={pkg.dice} extra={taken} />
          </div>

          <div className={stale ? "duel-rows stale" : "duel-rows"}>
            {rule && !ready && (
              <StageRow name="选骰" value={`${picked.length} / ${rule.count}`}>
                {palette}
              </StageRow>
            )}
            {cells.length > 0 && (
              <StageRow name="瞄准">
                {aim}
              </StageRow>
            )}
            {figures}
          </div>
          {guess && <p className="duel-notes">{guess}</p>}
          {notes}
        </div>

        <footer className="duel-foot">
          <p role="status">{p.error ?? refused}</p>
          {p.onBack && (
            <button type="button" onClick={back} disabled={sending}>
              {p.backLabel ?? "换个目标"}
            </button>
          )}
          <button type="button" className="primary duel-go" ref={go} onClick={() => void attack()} disabled={blocked || sending}>
            攻击
          </button>
        </footer>
      </section>
    </div>
  );
}

/** 平均数前面写“约”，字比数字小。 */
const About = ({ n, unit }: { n: string; unit: string }) => (
  <>
    <small>约</small>
    {n}
    <small className="unit">{unit}</small>
  </>
);

/** 一方：头像、名字、身上的状态，进攻方下面是武器。 */
export function Side({ who, foe, children }: { who: Combatant; foe?: boolean; children?: ReactNode }) {
  return (
    <div className={`duel-side ${foe ? "foe" : ""} ${who.seat ?? "neutral"}`}>
      <Portrait who={who} />
      <div className="duel-who">
        <strong>{who.name}</strong>
        {children}
        {who.conditions.length > 0 && (
          <span className="duel-conds">
            {who.conditions.map((c) => (
              <span key={c.id} style={{ ["--c" as string]: c.color }} title={c.textZh ?? undefined}>
                {zhName(c)}
              </span>
            ))}
          </span>
        )}
      </div>
    </div>
  );
}

/** 一方要掷的骰子，下面写多出来的骰子和加成是谁给的。slots 是自己挑骰子时的空位，点已挑的就放回去。 */
function Pool({ ids, dice, extra, foe, slots }: {
  ids: string[];
  dice: Lookup["pkg"]["dice"];
  extra: ReturnType<typeof extras>;
  foe?: boolean;
  slots?: { count: number; picked: string[]; onDrop: (i: number) => void };
}) {
  const def = (id: string | undefined) => dice.find((d) => d.id === id);
  return (
    <div className={foe ? "duel-pool foe" : "duel-pool"}>
      <span className="duel-dice">
        {slots
          ? Array.from({ length: slots.count }, (_, i) => {
              const d = def(slots.picked[i]);
              return <PickDie key={i} def={d} label={d ? `放回${zhName(d)}` : "还没选"} disabled={!d} onClick={() => slots.onDrop(i)} />;
            })
          : ids.map((id, i) => <PoolDie key={i} def={def(id)} />)}
        {!slots && ids.length === 0 && <em>{foe ? "没有防御骰" : "没有骰子"}</em>}
      </span>
      <Extras items={extra} dice={dice} />
    </div>
  );
}

/** 目标站的那一格，只在拿不到预览、要自己量距离时用；门在格子边上，量不了。 */
function standingOn(target: AttackTarget, view: Lookup["view"]): Cell[] {
  const at = target.kind === "figure" ? view.figures.find((f) => f.id === target.id) : target.kind === "token" ? view.tokens.find((t) => t.id === target.id) : undefined;
  return at && at.x !== null && at.y !== null ? [{ x: at.x, y: at.y }] : [];
}

/**
 * 大型目标的占格小图，格里写距离。哪一格都能点：测距把目标自己的身体也算成遮挡，和攻击的视线判定不一样，
 * 不能拿来说“看不见”。打不了的格由攻击预览说明原因。
 */
function AimGrid({ cells, measured, at, onPick }: { cells: Cell[]; measured: Measured; at?: Cell; onPick: (c: Cell) => void }) {
  const left = Math.min(...cells.map((c) => c.x));
  const top = Math.min(...cells.map((c) => c.y));
  return (
    <span className="duel-aim" role="group" aria-label="瞄准哪一格">
      {cells.map((c) => {
        const on = c.x === at?.x && c.y === at?.y;
        return (
          <button
            key={cellKey(c)}
            type="button"
            style={{ gridColumn: c.x - left + 1, gridRow: c.y - top + 1 }}
            className={on ? "on" : undefined}
            aria-pressed={on}
            aria-label={`第 ${c.y + 1} 行第 ${c.x + 1} 列`}
            onClick={() => onPick(c)}
          >
            {measured.get(cellKey(c))?.distance ?? ""}
            {measured.get(cellKey(c))?.distance != null && <small>格</small>}
          </button>
        );
      })}
    </span>
  );
}

type Measured = Map<string, { distance: number | null; los: boolean }>;

/** 大型目标各占格的距离和视线。桌面变了重新量；量不出来的当作还不知道，不挡着选。 */
function useCells(cells: Cell[], from: string, query: AttackConfirmProps["queryMeasure"], order: number): Measured {
  const [got, setGot] = useState<Measured>(() => new Map());
  const key = cells.map(cellKey).join(" ");
  useEffect(() => {
    if (!cells.length) return;
    let live = true;
    void Promise.all(cells.map((c) => query({ figureId: from }, c).then((m) => [cellKey(c), { distance: m.distance, los: m.los }] as const, () => null))).then((all) => {
      if (live) setGot(new Map(all.filter((x) => x !== null)));
    });
    return () => {
      live = false;
    };
    // cells 按内容比（key），order 是桌面的版本。
  }, [key, from, order]);
  return got;
}

/**
 * 问服务器这一下打得怎么样。换了武器、骰子或瞄准的格，旧数字说的是另一下，马上收起来；只是桌面变了就压暗留着，免得整块闪。
 * 问不到（旧服务器没有这个接口、断线）时 preview 是 null，面板照样能攻击。
 * request 是 null 就先不问。stale 是这一问的回话还没到。
 */
function usePreview(query: AttackConfirmProps["queryPreview"], request: AttackPreviewRequest | null, order: number) {
  const asking = JSON.stringify(request);
  const key = `${order} ${asking}`;
  const [got, setGot] = useState<{ asking: string; key: string; preview: AttackPreview | null } | null>(null);
  useEffect(() => {
    if (!request) return;
    let live = true;
    query(request).then(
      (preview) => live && setGot({ asking, key, preview }),
      (e) => {
        console.info(`[tactable] 攻击预览没有拿到，面板只列骰子和距离：${e instanceof Error ? e.message : String(e)}`);
        if (live) setGot({ asking, key, preview: null });
      },
    );
    return () => {
      live = false;
    };
    // key 就是这次提问的全部内容。
  }, [key]);
  return { preview: got?.asking === asking ? got.preview : null, stale: got?.key !== key };
}
