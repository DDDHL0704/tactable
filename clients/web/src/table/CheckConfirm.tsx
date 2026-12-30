import { useEffect, useRef, useState } from "react";
import type { AttackTarget, InteractionOptionPreview, InteractionPreview, InteractionPreviewRequest } from "../api/types";
import { Side } from "./AttackConfirm";
import { BridgeCard, BridgeFrame, Key, Readout } from "./BridgeStage";
import { checkTarget, combatant, mean, nobody, percent, uncounted, type Lookup } from "./attackPlan";
import { answerOf, deedOf, type PickedDeed, possibleChecks, successBars } from "./checkPlan";
import { attributeName } from "./labels";
import type { Skin } from "./skin";
import { covered, Extras, Pips, PoolDie, StageRow, useDuelKeys } from "./stageParts";
import { SurgeIcon } from "./UnitStats";

export type CheckConfirmProps = {
  look: Lookup;
  figureId: string;
  target: AttackTarget;
  /** 桌上找不到这个目标（区域）时用的名字。 */
  targetName: string | null;
  /** 弹出来之前已经问到的那一份。 */
  first: InteractionPreview;
  queryPreview: (r: InteractionPreviewRequest) => Promise<InteractionPreview | null>;
  /** 上一次提交没成功的原因。 */
  error: string | null;
  /** deed 是挑好的做法，服务器还会再问一遍，由桌面替玩家答。不用挑的时候服务器不问，给 null。 */
  onCheck: (deed: PickedDeed | null) => Promise<boolean>;
  onBack: () => void;
  skin?: Skin | null;
};

/** 双击目标的第二下不算。 */
const SETTLE = 250;

type Check = NonNullable<InteractionOptionPreview["check"]>;
const toneOf = (odds: Check["odds"]): "good" | "bad" | undefined => (!odds ? undefined : odds.pass >= 1 - 1e-9 ? "good" : odds.pass <= 1e-9 ? "bad" : undefined);

/** 检定确认：掷骰之前看清用什么属性、几颗骰子、要几个成功、有多大把握，过和没过各会怎样。数字都来自服务器。 */
export function CheckConfirm(p: CheckConfirmProps) {
  const { pkg } = p.look;
  const preview = usePreview(p);
  // 桌面变了会重问一次，先后可能不同：挑过的那项按位置和文字一起认，换了位置再按文字找。
  const [picked, setPicked] = useState<{ at: number; label: string } | null>(null);
  const kept = picked && (preview.options[picked.at]?.label === picked.label ? preview.options[picked.at] : preview.options.find((o) => o.label === picked.label));
  const option = kept ?? preview.options.find((o) => o.check) ?? preview.options[0];
  // 标记还盖着，考哪一项没定：几种可能都列出来，不给选。
  const maybe = possibleChecks(preview);
  const check = maybe.length ? null : (option?.check ?? null);
  const me = combatant({ kind: "figure", id: p.figureId }, p.look);
  const foe = checkTarget(p.target, p.look) ?? nobody(p.targetName ?? "目标", null);
  const refused = preview.canSubmit && option ? null : (preview.reason ?? "现在不能互动");

  const opened = useRef(performance.now());
  const [sending, setSending] = useState(false);
  const submit = async () => {
    if (sending || refused || performance.now() - opened.current < SETTLE) return;
    setSending(true);
    if (!(await p.onCheck(answerOf(preview, option)))) setSending(false);
  };
  const back = () => {
    if (!sending && performance.now() - opened.current >= SETTLE) p.onBack();
  };
  const panel = useRef<HTMLElement>(null);
  const go = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!covered(panel.current)) go.current?.focus({ preventScroll: true });
  }, []);
  useDuelKeys(panel, go, { enter: () => void submit(), escape: back });

  if (!me) return null;
  const odds = check?.odds;
  const bars = odds ? successBars(odds.successes, check!.required) : [];
  const tallest = Math.max(...bars.map((b) => b.p), 0.01);
  const needs = [...new Set((check ? [check] : maybe).map((c) => c.required))];
  // 选项之间只差属性时按钮只写属性，做的事不同就写全。
  const same = new Set(preview.options.map(deedOf)).size === 1;
  const nameOf = (o: InteractionPreview["options"][number]) => (same && o.check ? `${attributeName(o.check.attribute)}检定` : deedOf(o));

  const deeds = (
    <span className="duel-weapons" role="group" aria-label="怎么做">
      {preview.options.map((o, i) => (
        <button key={i} type="button" className={o === option ? "on" : undefined} aria-pressed={o === option} onClick={() => setPicked({ at: i, label: o.label })}>
          {nameOf(o)}
        </button>
      ))}
    </span>
  );
  const rolls = (check ? [check] : maybe).some((c) => c.dice.length);
  const act = check || maybe.length ? (rolls ? "掷骰" : "检定") : "互动";
  const rows = (
    <>
      <div className={maybe.length ? "duel-rows maybe" : "duel-rows"}>
        {maybe.length > 0 && <p className="duel-maybe">标记还盖着，考其中哪一项由正面决定，开始了才知道。</p>}
        {maybe.map((c, i) => (
          <StageRow key={i} name={attributeName(c.attribute)} value={c.odds && <><small>通过</small>{percent(c.odds.pass)}</>} tone={toneOf(c.odds)}>
            <TestDice check={c} dice={pkg.dice} />
            {(needs.length > 1 || c.priorRetained > 0) && <p>要 {c.required} 个成功{c.priorRetained > 0 && `，上次留下 ${c.priorRetained} 个`}</p>}
          </StageRow>
        ))}
        {odds && check!.dice.length > 0 && (
          <StageRow name="成功" value={<><small>约</small>{mean(odds.successMean)}<small className="unit">个</small></>}>
            掷出的每个 <i className="s-surge"><SurgeIcon /></i> 算 1 个成功{check!.priorRetained > 0 && `，加上次留下的 ${check!.priorRetained} 个`}
            <ol className="duel-bars" aria-label="每个成功数的概率">
              {bars.map((b) => (
                <li key={b.from} className={b.pass ? "pass" : "none"}>
                  <span>{b.p > 0 ? percent(b.p).replace("不到 ", "<") : ""}</span>
                  <i style={{ height: b.p > 0 ? Math.max(2, Math.round((b.p / tallest) * 36)) : 0 }} />
                  <b>{b.more ? `≥${b.from}` : b.from}</b>
                </li>
              ))}
            </ol>
          </StageRow>
        )}
        {check && (
          <StageRow name="要求" value={odds && <><small>通过</small>{percent(odds.pass)}</>} tone={toneOf(odds ?? null)}>
            <Pips need={check.required} have={check.priorRetained} />
            {check.priorRetained > 0 && <p>上次留下 {check.priorRetained} 个，这次再要 {Math.max(0, check.required - check.priorRetained)} 个</p>}
          </StageRow>
        )}
        {maybe.some((c) => toneOf(c.odds) !== "good") && (
          <StageRow name="结果">
            <p>没过：{maybe[0].keeps ? "掷出的成功留着，下次接着算" : "掷出的成功不留到下次"}</p>
          </StageRow>
        )}
        {option && !maybe.length && (
          <StageRow name="结果">
            <p>{check ? `通过：${option.result ?? deedOf(option)}` : (option.result ?? deedOf(option))}</p>
            {check && !(odds && odds.pass >= 1 - 1e-9) && <p>没过：{check.keeps ? "掷出的成功留着，下次接着算" : "掷出的成功不留到下次"}</p>}
          </StageRow>
        )}
      </div>
      {preview.notes.length > 0 && <p className="duel-notes">没算进去：{uncounted(preview.notes)}</p>}
    </>
  );

  if (p.skin) {
    const say = p.error ?? refused;
    const pass = (c: Check) => ({ n: c.odds ? percent(c.odds.pass).replace("不到 ", "<") : "–", tone: toneOf(c.odds) });
    return (
      <BridgeFrame
        label={`${me.name}对${foe.name}做检定`}
        box={panel}
        onLeave={back}
        left={
          <BridgeCard who={me} gear={preview.options.length > 1 && !maybe.length ? null : maybe.length ? deedOf(option) : check && `${attributeName(check.attribute)}检定`} dice={check?.dice.map((d) => pkg.dice.find((x) => x.id === d.dieId))}>
            {preview.options.length > 1 && !maybe.length && deeds}
          </BridgeCard>
        }
        right={<BridgeCard who={foe} foe gear={needs.length === 1 && `要 ${needs[0]} 个成功`} />}
        screen={
          maybe.length ? (
            <Readout items={maybe.map((c) => ({ ...pass(c), label: `${attributeName(c.attribute)}检定通过` }))} />
          ) : check ? (
            <Readout items={[{ ...pass(check), label: "通过" }, { n: odds ? mean(odds.successMean) : "–", label: "平均成功" }, { n: check.required, label: "要几个" }]} />
          ) : (
            <p className="bt-word">{option && deedOf(option)}</p>
          )
        }
        how={(check || maybe.length > 0) && rows}
        say={
          say ? (
            <p role="status" className="bad">{say}</p>
          ) : maybe.length ? (
            <p>标记还盖着，考哪一项由正面决定</p>
          ) : (
            option && (
              <>
                <p>{check ? `通过就${option.result ?? deedOf(option)}` : option.result}</p>
                {check && check.priorRetained > 0 && <small>上次留下 {check.priorRetained} 个，这次再要 {Math.max(0, check.required - check.priorRetained)} 个</small>}
              </>
            )
          )
        }
        keys={
          <>
            <Key onClick={back} disabled={sending}>先不做</Key>
            <Key tone="fire" className="duel-go" ref={go} onClick={() => void submit()} disabled={Boolean(refused) || sending}>
              {act}
            </Key>
          </>
        }
      />
    );
  }

  return (
    <div className="modal-backdrop duel-backdrop" onClick={(e) => e.target === e.currentTarget && back()}>
      <section className="duel" role="dialog" aria-modal="true" aria-label={`${me.name}对${foe.name}做检定`} ref={panel}>
        <div className="duel-body">
          <div className="duel-sides">
            <Side who={me}>
              {maybe.length > 0 ? (
                <span className="duel-with">{deedOf(option)}</span>
              ) : preview.options.length > 1 ? (
                deeds
              ) : (
                check && <span className="duel-with">{attributeName(check.attribute)}检定</span>
              )}
            </Side>
            <span className="duel-mid check">
              {needs.length > 0 && <SurgeIcon />}
              {needs.length === 1 && <b>要 {needs[0]} 个</b>}
            </span>
            <Side who={foe} foe />
            {check && (
              <div className="duel-pool wide">
                <TestDice check={check} dice={pkg.dice} />
              </div>
            )}
          </div>

          {rows}
        </div>
        <footer className="duel-foot">
          <p role="status">{p.error ?? refused}</p>
          <button type="button" onClick={back} disabled={sending}>
            先不做
          </button>
          <button type="button" className="primary duel-go" ref={go} onClick={() => void submit()} disabled={Boolean(refused) || sending}>
            {act}
          </button>
        </footer>
      </section>
    </div>
  );
}

/** 一次检定掷的骰子，下面写多出来的骰子和加成是谁给的。 */
function TestDice({ check, dice }: { check: Check; dice: Lookup["pkg"]["dice"] }) {
  return (
    <>
      <span className="duel-dice">
        {check.dice.map((d, i) => (
          <PoolDie key={i} def={dice.find((x) => x.id === d.dieId)} />
        ))}
        {!check.dice.length && <em>没有这项属性的骰子，固定 {check.automaticSuccesses ?? 0} 个成功</em>}
      </span>
      <Extras
        dice={dice}
        items={[
          ...check.dice.flatMap((d, i) => (d.source ? [{ key: `d${i}`, dieId: d.dieId, count: 1, text: d.source }] : [])),
          ...check.modifiers.map((m, i) => ({ key: `m${i}`, count: 1, text: `${m.source ?? "加成"} ${m.amount > 0 ? "+" : "−"}${Math.abs(m.amount)} 个成功` })),
        ]}
      />
    </>
  );
}

/** 桌面变了就重问一次；问不到就留着上一份，能不能做提交时由服务器说。 */
function usePreview({ look: { view }, figureId, target, first, queryPreview }: CheckConfirmProps) {
  const [got, setGot] = useState(first);
  const order = view.viewOrder ?? view.seq;
  const asked = useRef(order);
  useEffect(() => {
    if (asked.current === order) return;
    asked.current = order;
    let live = true;
    queryPreview({ figureId, target }).then(
      (next) => live && next && setGot(next),
      () => {},
    );
    return () => {
      live = false;
    };
  }, [order]);
  return got;
}
