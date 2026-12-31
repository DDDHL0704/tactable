import { useEffect, useMemo, useState } from "react";
import type { RewardPick } from "./BridgeEnd";
import { assigned, nextGrant, recipientsOf, type Picks } from "./payout";
import { heroName } from "./Preparation";
import type { CampaignHero, RewardPreview } from "./story";

/**
 * 手动宣布的结局：奖励给谁服务器不逐笔来问，在结算屏里一笔一笔选好，随结算一起交。
 * 选的只留在自己这边，交之前都能重新分。自动结束的由服务器来问，不走这里（on 为 false）。
 */
export function useHandOut({ on, resultId, preview, heroes }: { on: boolean; resultId?: string; preview: RewardPreview | null; heroes?: CampaignHero[] | null }) {
  const [picks, setPicks] = useState<Picks>({});
  // 撤销后重新宣布，从头选。
  useEffect(() => setPicks({}), [resultId]);
  const made = Object.keys(picks).length > 0;
  const filled = useMemo(() => (on && made && preview ? assigned(preview, picks) : preview), [on, made, preview, picks]);
  const next = on && preview ? nextGrant(preview, picks) : null;
  // 英雄名单要等存档读回来，没读到先摆着账。
  const pick: RewardPick | null =
    next && heroes?.length
      ? { id: next.id, prompt: "奖励给谁", prize: next.prize, options: heroes.map((h) => ({ id: `hero:${h.id}`, label: heroName(h) })), sending: false, onPick: (o) => setPicks((p) => ({ ...p, [next.id]: o.slice("hero:".length) })) }
      : null;
  return {
    /** 选好的已经填进去的预填，账照它算。 */
    preview: filled,
    pick,
    /** 都定了才有，结算时交给服务器。 */
    recipients: on && preview && !next ? recipientsOf(preview, picks) : null,
    onRedo: on && made ? () => setPicks({}) : undefined,
  };
}
