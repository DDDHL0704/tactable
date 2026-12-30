// 指挥官方的威胁：状态条上写现在有多少、每轮涨多少；部署和增援的价钱前面画同一个图标，看得出花的是它。

import type { Tracker } from "../api/types";
import { IconThreat } from "../ui/icons";

/** gain 由服务器给：0 是算准了不涨，要写出来；没给是算不准，只写现在有多少，不拿威胁等级去猜。 */
export function ThreatValue({ value, level, gain }: { value: number; level?: Tracker; gain?: number | null }) {
  return (
    <span className="hud-threat" title={`用来部署和增援${level ? `（威胁等级 ${level.value}）` : ""}`}>
      <IconThreat size={13} /> 威胁 <b>{value}</b>
      {gain != null && (
        <span className="hud-gain">
          <span>，</span>
          {gain ? `每轮 +${gain}` : "本轮不涨"}
        </span>
      )}
    </span>
  );
}

/** null 是服务器和卡上都没有价钱。 */
export function ThreatCost({ cost }: { cost: number | null }) {
  return (
    <i className="deploy-cost">
      <IconThreat size={11} />
      {cost ?? "—"}
    </i>
  );
}
