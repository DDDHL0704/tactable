import { useState } from "react";
import type { ContentPackage, DieDef, DieFace, Op, Roll, RollDie, TableView, TokenDef, UnitDef } from "../api/types";
import { IconShield } from "../ui/icons";
import { figureName, zhName } from "./labels";
import { targetName } from "./objects";

type Props = {
  view: TableView;
  pkg: ContentPackage;
  units: Map<string, UnitDef>;
  run: (op: Op) => Promise<unknown>;
};

/** 骰面上的符号，用小图标加数量画出来；有 label 的直接显示 label。 */
const sym = {
  damage: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <path d="M8 1l1.6 4 4.2-1.4-2.6 3.6L15 9l-4.2.5.8 4.3L8 11.4 4.4 13.8l.8-4.3L1 9l3.8-1.8L2.2 3.6 6.4 5z" fill="currentColor" />
    </svg>
  ),
  surge: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <path d="M9.5 1 3 9h4l-1 6 6.5-8h-4z" fill="currentColor" />
    </svg>
  ),
  block: <IconShield size={12} />,
  evade: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <path d="M3 11c1.5-5 7-7 10-4M13 7V3.5M13 7H9.5" stroke="currentColor" strokeWidth="1.8" fill="none" strokeLinecap="round" />
    </svg>
  ),
  dodge: (
    <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden>
      <circle cx="8" cy="8" r="5.5" stroke="currentColor" strokeWidth="1.8" fill="none" />
      <path d="M4.2 11.8 11.8 4.2" stroke="currentColor" strokeWidth="1.8" />
    </svg>
  ),
};

function FaceView({ face }: { face: DieFace | undefined }) {
  if (!face) return <span className="face-blank">?</span>;
  if (face.label) return <span className="face-label-text">{face.label}</span>;
  const parts: React.ReactNode[] = [];
  if (face.accuracy) parts.push(<b key="a" className="acc">{face.accuracy}</b>);
  (["damage", "surge", "block", "evade", "dodge"] as const).forEach((k) => {
    const n = face[k] ?? 0;
    for (let i = 0; i < n; i++) parts.push(<i key={`${k}${i}`} className={`s-${k}`}>{sym[k]}</i>);
  });
  return parts.length ? <>{parts}</> : <span className="face-blank">·</span>;
}

function Die({ die, def, onReroll, onRemove, disabled }: { die: RollDie; def: DieDef | undefined; onReroll: () => void; onRemove: () => void; disabled: boolean }) {
  return (
    <span className={die.rerolled ? "die-face rerolled" : "die-face"} style={{ ["--die" as string]: def?.color ?? "#777" }} title={def && zhName(def)}>
      <span className="die-symbols">
        <FaceView face={def?.faces[die.face]} />
      </span>
      {!disabled && (
        <span className="die-tools">
          <button title="重掷" onClick={onReroll}>
            ⟳
          </button>
          <button title="去掉" onClick={onRemove}>
            ×
          </button>
        </span>
      )}
    </span>
  );
}


export function DicePanel({ view, pkg, units, run }: Props) {
  const [tray, setTray] = useState<string[]>([]);
  const [trayOpen, setTrayOpen] = useState(false);
  const [expanded, setExpanded] = useState<string | null>(null);
  const dice = new Map(pkg.dice.map((d) => [d.id, d]));
  const tokenDefs = new Map(pkg.tokens.map((t) => [t.id, t]));
  const seated = view.you !== null;
  const rolls = view.rolls.slice(-6).reverse();
  const latest = rolls[0];
  const shown = rolls.find((r) => r.id === expanded) ?? latest;

  if (!latest && !trayOpen) {
    return (
      <div className="dice-dock">
        <button className="dice-toggle" disabled={!seated} onClick={() => setTrayOpen(true)} title="自由掷骰">
          {sym.damage}
          掷骰
        </button>
      </div>
    );
  }

  return (
    <section className="dice-panel">
      {shown && <RollCard key={shown.id} roll={shown} view={view} pkg={pkg} dice={dice} units={units} tokenDefs={tokenDefs} run={run} seated={seated} />}
      {rolls.length > 1 && (
        <ol className="roll-history">
          {rolls
            .filter((r) => r !== shown)
            .map((r) => (
              <li key={r.id}>
                <button onClick={() => setExpanded(r.id)}>
                  <i className={`seat-tick ${r.seat}`} />
                  {rollTitle(r, view, units, tokenDefs)}
                  {r.tally && <b>{r.tally.hit === false ? "未命中" : r.tally.netDamage}</b>}
                </button>
              </li>
            ))}
        </ol>
      )}
      <div className="tray">
        {trayOpen ? (
          <>
            <div className="tray-pool">
              {tray.map((id, i) => (
                <button key={i} className="die-chip" style={{ ["--die" as string]: dice.get(id)?.color }} onClick={() => setTray((t) => t.filter((_, j) => j !== i))}>
                  {dice.has(id) ? zhName(dice.get(id)!) : id}
                </button>
              ))}
            </div>
            <div className="tray-options">
              {pkg.dice.map((d) => (
                <button key={d.id} className="die-add" style={{ ["--die" as string]: d.color }} onClick={() => setTray((t) => [...t, d.id])}>
                  +{zhName(d)}
                </button>
              ))}
            </div>
            <div className="tray-actions">
              <button onClick={() => (setTrayOpen(false), setTray([]))}>收起</button>
              <button
                className="primary"
                disabled={tray.length === 0}
                onClick={() => {
                  setExpanded(null);
                  void run({ type: "dice.roll", dice: tray });
                }}
              >
                掷 {tray.length || ""}
              </button>
            </div>
          </>
        ) : (
          <button className="dice-toggle" disabled={!seated} onClick={() => setTrayOpen(true)}>
            {sym.damage}
            自由掷骰
          </button>
        )}
      </div>
    </section>
  );
}

function rollTitle(r: Roll, view: TableView, units: Map<string, UnitDef>, tokenDefs: Map<string, TokenDef>) {
  if (r.kind !== "attack") return r.label ?? "自由掷骰";
  const a = view.figures.find((f) => f.id === r.attackerFigureId);
  return `${figureName(a, units)} → ${targetName(r, view, units, tokenDefs)}`;
}

function RollCard(p: { roll: Roll; view: TableView; pkg: ContentPackage; dice: Map<string, DieDef>; units: Map<string, UnitDef>; tokenDefs: Map<string, TokenDef>; run: Props["run"]; seated: boolean }) {
  const { roll: r, dice, units } = p;
  const [adjusting, setAdjusting] = useState(false);
  const locked = !p.seated || r.applied;
  const op = (o: Omit<Op, "type"> & { type: string }) => void p.run({ rollId: r.id, ...o });
  const attacker = p.view.figures.find((f) => f.id === r.attackerFigureId);
  const unit = attacker ? units.get(attacker.unitDefId) : undefined;
  const t = r.tally;
  const pools = r.kind === "attack" ? (["attack", "defense"] as const) : (["free"] as const);
  const [adding, setAdding] = useState<"attack" | "defense" | "free" | null>(null);

  return (
    <div className={`roll-card ${r.seat}`}>
      <header>
        <i className={`seat-tick ${r.seat}`} />
        <strong>{rollTitle(r, p.view, units, p.tokenDefs)}</strong>
        {r.measure && (
          <span className="roll-measure">
            {r.measure.distance ?? "—"} 格{r.measure.los ? "" : " · 无视线"}
          </span>
        )}
      </header>
      {pools.map((pool) => {
        const list = r.dice.map((d, i) => [d, i] as const).filter(([d]) => d.pool === pool);
        return (
          <div key={pool} className={`roll-pool ${pool}`}>
            {list.map(([d, i]) => (
              <Die
                key={i}
                die={d}
                def={dice.get(d.dieId)}
                disabled={locked}
                onReroll={() => op({ type: "roll.reroll", dieIndex: i })}
                onRemove={() => op({ type: "roll.removeDie", dieIndex: i })}
              />
            ))}
            {!locked && (
              <span className="add-die">
                <button className="die-plus" onClick={() => setAdding(adding === pool ? null : pool)} title="加骰">
                  +
                </button>
                {adding === pool && (
                  <span className="add-menu">
                    {p.pkg.dice
                      .filter((d) => pool === "free" || d.pool === pool)
                      .map((d) => (
                        <button
                          key={d.id}
                          className="die-add"
                          style={{ ["--die" as string]: d.color }}
                          onClick={() => {
                            setAdding(null);
                            op({ type: "roll.addDice", dice: [d.id], pool });
                          }}
                        >
                          {zhName(d)}
                        </button>
                      ))}
                  </span>
                )}
              </span>
            )}
          </div>
        );
      })}
      {t && (
        <div className="tally">
          <span title="伤害" className="s-damage">
            {sym.damage}
            {t.damage}
          </span>
          <span title="涌动（已抵掉闪避）" className="s-surge">
            {sym.surge}
            {t.netSurge}
          </span>
          {r.measure?.ranged !== false && (
            <span title="精度 / 距离" className={t.hit === false && t.dodge === 0 ? "acc short" : "acc"}>
              精 {t.accuracy}
              {r.measure?.distance != null && <small>/{r.measure.distance}</small>}
            </span>
          )}
          <span title="格挡" className="s-block">
            {sym.block}
            {t.block}
          </span>
          {t.dodge > 0 && (
            <span title="躲开" className="s-dodge">
              {sym.dodge}
            </span>
          )}
          <span className="spacer" />
          <span className={t.hit === false ? "verdict miss" : t.hit === null ? "verdict unknown" : "verdict"}>
            {t.hit === false ? "未命中" : <>{t.netDamage}<small> 伤</small></>}
          </span>
        </div>
      )}
      {t && !locked && unit && (unit.surges?.length ?? 0) > 0 && (
        <div className="surge-buttons">
          {unit.surges!.map((s, i) => {
            // 有中文说明就按中文显示、记日志，原文放悬停提示。
            const text = s.textZh?.trim() || s.text || "";
            return (
            <button
              key={i}
              disabled={t.netSurge < s.cost}
              title={s.textZh?.trim() && s.text ? s.text : undefined}
              onClick={() => op({ type: "roll.modify", surgeSpent: s.cost, damage: s.damage ?? 0, pierce: s.pierce ?? 0, note: text || undefined })}
            >
              <span className="s-surge">
                {sym.surge}
                {s.cost}
              </span>
              {[s.damage ? `+${s.damage} 伤` : "", s.pierce ? `穿 ${s.pierce}` : "", text].filter(Boolean).join(" ")}
            </button>
            );
          })}
        </div>
      )}
      {!t && <FreeTotal roll={r} dice={dice} />}
      {r.modifiers.notes.length > 0 && <p className="roll-notes muted">{r.modifiers.notes.join(" · ")}</p>}
      {!locked && (
        <div className="roll-actions">
          <button className={adjusting ? "on" : ""} onClick={() => setAdjusting((v) => !v)}>
            修正
          </button>
          <span className="spacer" />
          {r.kind === "attack" && (
            <button className="primary" disabled={t?.hit === false} onClick={() => op({ type: "attack.apply" })}>
              结算 {t?.netDamage ?? 0} 伤
            </button>
          )}
        </div>
      )}
      {r.applied && <div className="applied">已结算</div>}
      {adjusting && !locked && (
        <div className="modifiers">
          {(r.kind === "attack" ? (["damage", "surge", "accuracy", "pierce", "block", "evade"] as const) : (["damage", "surge", "accuracy", "block", "evade"] as const)).map((k) => (
            <span key={k} className="mod">
              <small>{modName[k]}</small>
              <button onClick={() => op({ type: "roll.modify", [k]: -1 })}>−</button>
              <b>{r.modifiers[k] > 0 ? `+${r.modifiers[k]}` : r.modifiers[k]}</b>
              <button onClick={() => op({ type: "roll.modify", [k]: 1 })}>+</button>
            </span>
          ))}
        </div>
      )}
    </div>
  );
}

/** 自由掷骰服务器不算汇总，这里把各符号加起来方便看。 */
function FreeTotal({ roll, dice }: { roll: Roll; dice: Map<string, DieDef> }) {
  const keys = ["damage", "surge", "accuracy", "block", "evade", "dodge"] as const;
  const sum = Object.fromEntries(keys.map((k) => [k, 0])) as Record<(typeof keys)[number], number>;
  for (const d of roll.dice) {
    const f = dice.get(d.dieId)?.faces[d.face];
    if (f) keys.forEach((k) => (sum[k] += f[k] ?? 0));
  }
  const m = roll.modifiers;
  sum.damage += m.damage;
  sum.surge += m.surge;
  sum.accuracy += m.accuracy;
  sum.block += m.block;
  sum.evade += m.evade;
  const shown = keys.filter((k) => sum[k]);
  if (!shown.length) return null;
  return (
    <div className="tally">
      {shown.map((k) =>
        k === "accuracy" ? (
          <span key={k} className="acc">
            精 {sum[k]}
          </span>
        ) : (
          <span key={k} className={`s-${k}`}>
            {sym[k]}
            {sum[k]}
          </span>
        ),
      )}
    </div>
  );
}

const modName = { damage: "伤害", surge: "涌动", accuracy: "精度", pierce: "穿透", block: "格挡", evade: "闪避" };
