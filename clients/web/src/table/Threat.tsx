// 指挥官方的威胁：状态条上写现在有多少、每轮涨多少；部署和增援的价钱前面画同一个图标，看得出花的是它。

import type { DeploymentOption, Tracker } from "../api/types";
import { IconThreat } from "../ui/icons";

/** gain 由服务器给：0 是算准了不涨，要写出来；没给是算不准，只写现在有多少，不拿威胁等级去猜。 */
export function ThreatValue({ value, level, gain }: { value: number; level?: Tracker; gain?: number | null }) {
  return (
    <span className="hud-threat" title={`用来部署和增援${level ? `（威胁等级 ${level.value}）` : ""}`}>
      <IconThreat size={13} /> 威胁 <b>{value}</b>
      {gain != null && <span className="hud-gain">{gain ? `，每轮 +${gain}` : "，本轮不涨"}</span>}
    </span>
  );
}

/** 部署和增援写真要付的价，减过的把牌上原价划掉放前面。怎么付还要玩家选的写待定，不替服务器算。 */
export function ThreatCost({ of }: { of: DeploymentOption }) {
  const { cost, baseCost, actualCost, costPending } = of;
  return (
    <i className="deploy-cost">
      <IconThreat size={11} />
      {costPending ? (
        <>
          待定 <small>原 {baseCost ?? cost}</small>
        </>
      ) : (
        <>
          {cost! > actualCost! && <s>{cost}</s>}
          {actualCost}
        </>
      )}
    </i>
  );
}

/** 价签的悬停提示。候选都付得起，余额不会是负的。 */
export const costTitle = ({ cost, baseCost, actualCost, costPending }: DeploymentOption, threat: number) =>
  costPending ? `原价 ${baseCost ?? cost}，实付看接下来怎么选` : `花 ${actualCost} 点威胁，剩 ${threat - actualCost!}`;
