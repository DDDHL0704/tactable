import type { Roll } from "../api/types";
import { playCue } from "../ui/sound";
import { Side } from "./AttackConfirm";
import { nobody, roller, checkTarget } from "./attackPlan";
import type { BattleStageProps } from "./BattleStage";
import { diceUse } from "./choiceDice";
import { CHECK_STEPS, checkConclusion, checkResults, checkTerms, keptText } from "./checkPlan";
import { attributeName } from "./labels";
import { asking, RerollRow, StageDice, StageShell, usePickedDie, useStage } from "./StageShell";
import { Pips, StageRow, Sum } from "./stageParts";
import { SurgeIcon } from "./UnitStats";

/** 检定过程：骰子落定后，成功数怎么来的、够不够、带来什么，一行行出来。和攻击用同一个外壳。 */
export function CheckStage({ look, battle, choice, panel, sending, onResolve, name, still, roll: r }: BattleStageProps & { roll: Roll }) {
  const { view, pkg } = look;
  const t = r.test!;
  const { step, done, settled, rolling, shell } = useStage({ battle, roll: r, last: CHECK_STEPS, still, onSettled: () => t.passed && playCue("pass") });
  const me = roller(r, look);
  // 对自己做的检定、效果和剧情引出的检定没有对象。
  const on = r.target && !(r.target.kind === "figure" && r.target.id === r.attackerFigureId) ? r.target : null;
  const foe = on && (checkTarget(on, look) ?? (battle.before && checkTarget(on, { ...look, view: battle.before })) ?? nobody(r.targetLabel ?? "目标", null));
  const ask = asking(choice, r, [me.name, foe?.name ?? ""], view, name);
  const what = `${attributeName(r.label)}检定`;
  // 问要不要付疲劳重掷时还没轮到点骰子，两个选项也摆在这一行，挨着“差几个”好判断。
  const paying = ask.mine && diceUse(ask.mine) === "askReroll" ? (ask.mine.options ?? []) : null;
  const pick = usePickedDie(ask);
  const results = checkResults(r, view);
  const kept = keptText(t);
  const short = t.required - t.total;

  return (
    <StageShell label={foe ? `${me.name}对${foe.name}做${what}` : `${me.name}做${what}`} shell={shell} end={checkConclusion(r)} miss={!t.passed} waiting={ask.waiting}>
      <div className={foe ? "duel-sides" : "duel-sides alone"}>
        <Side who={me}>
          <span className="duel-with">{what}</span>
        </Side>
        <span className="duel-mid check">
          <SurgeIcon />
          <b>要 {t.required} 个</b>
        </span>
        {foe && <Side who={foe} foe />}
        <div className="duel-pool wide">
          <StageDice roll={r} pool="test" dice={pkg.dice} rolling={rolling} reroll={step > 0 ? ask.reroll : undefined} pick={pick} sending={sending} onResolve={onResolve} empty={t.automaticSuccesses === undefined ? "没有骰子" : "没有这项属性的骰子，按固定成功数算"} />
        </div>
      </div>

      <div className="duel-rows battle">
        {step > 0 && (ask.reroll.size > 0 || paying) && <RerollRow ask={ask} options={paying ?? ask.others} ways={pick.ways} sending={sending} onResolve={onResolve} />}
        <StageRow name="成功" shown={step >= 1} value={step >= 1 && <>{t.total}<small className="unit">个</small></>}>
          {step >= 1 && <Sum terms={checkTerms(t)} />}
        </StageRow>
        <StageRow name="要求" shown={step >= 2} value={step >= 2 && (r.applied ? (t.passed ? "通过" : "没过") : short > 0 ? <><small>还差</small>{short}<small className="unit">个</small></> : "够了")} tone={step >= 2 ? (t.passed ? "good" : r.applied ? "bad" : undefined) : undefined}>
          <Pips need={t.required} have={step >= 2 ? t.total : 0} />
        </StageRow>
        {/* 等人决定重不重掷时还没有结果，不摆一行空的。 */}
        {r.applied && (
          <StageRow name="结果" shown={settled}>
            {settled && (
              <>
                {kept && <p>{kept}</p>}
                {results.lines.map((l, i) => (
                  <p key={i}>{l}</p>
                ))}
                {results.more > 0 && <p className="duel-with">战报里还有 {results.more} 条</p>}
                {!kept && !results.lines.length && <p>{t.passed ? "通过" : "没有成功可以留到下次"}</p>}
              </>
            )}
          </StageRow>
        )}
      </div>
      {done && ask.mine && !ask.reroll.size && !paying && <div className="duel-ask">{panel}</div>}
    </StageShell>
  );
}
