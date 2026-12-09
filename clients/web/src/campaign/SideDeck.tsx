// 战役支线牌堆：出战英雄的个人支线、英雄方挑的、随机抽的洗成一堆，首关结算后翻几张，之后每打完一场翻开的支线再翻。
// 英雄方只能在翻开的里面挑。建堆、翻牌都由后端做，这里只显示牌堆和翻开的牌，以及英雄方挑牌的那一步。

import { useEffect, useRef, useState, type CSSProperties } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, Seat } from "../api/types";
import { zhName } from "../table/labels";
import type { CardIndex } from "./Preparation";
import { sideName, type CampaignStory, type SideDeckConfig, type SideDeckState, type Storybook } from "./story";

/** 悬停看中文牌面，没有中文时看原名。 */
const cardTip = (def: CardDef | undefined) => def?.textZh?.trim() || (def?.nameZh?.trim() ? def.name : undefined);

/** 卡图，没有图时写牌名。 */
function Face({ def }: { def: CardDef | undefined }) {
  return def?.image ? <img src={assetUrl(def.image)} alt="" loading="lazy" draggable={false} /> : <b>{def ? zhName(def) : "?"}</b>;
}

// 本机记下每个战役看过哪些翻开的牌，新翻开的只揭示一次，刷新不再播。
const seenKey = (campaignId: string) => `side-seen:${campaignId}`;
const readSeen = (campaignId: string) => new Set<string>(JSON.parse(localStorage.getItem(seenKey(campaignId)) ?? "[]"));

/**
 * 星图下面的支线牌堆：左边牌背写着还剩几张，右边并排翻开的、还没打的支线。
 * 打过的支线从这里拿走（星图和任务记录里有）。首关前牌都没翻，写一句首关后翻几张。
 * 新翻开的牌从背面翻过来；看过的记在本机，同一台设备只揭示一次。
 */
export function SideDeckStrip(props: { campaignId: string; deck: SideDeckState; config: SideDeckConfig | null; progress: CampaignStory; cards: CardIndex }) {
  const { campaignId, deck, config, progress, cards } = props;
  // 只在打开页面时读一次：这次页面上新出现的牌整段都算新的，动画跑完也不改类名，免得重渲染时重播。
  const seen = useRef<Set<string> | null>(null);
  seen.current ??= readSeen(campaignId);
  const ids = deck.revealed.map((r) => r.cardDefId);
  const idsKey = ids.join(",");
  useEffect(() => {
    if (ids.some((id) => !seen.current!.has(id))) localStorage.setItem(seenKey(campaignId), JSON.stringify(ids));
  }, [campaignId, idsKey]); // idsKey 就是 ids，变了才写

  const settled = new Set(progress.played.filter((p) => p.status === "settled").map((p) => p.missionId));
  const open = deck.revealed.filter((r) => !settled.has(r.missionId));
  const fresh = open.filter((r) => !seen.current!.has(r.cardDefId));
  return (
    <div className="sd-strip">
      <div className={deck.remaining ? "sd-pile" : "sd-pile empty"} title={`牌堆还剩 ${deck.remaining} 张`}>
        <span className="sd-back" />
        <b>{deck.remaining}</b>
      </div>
      {open.length > 0 && (
        <ol className="sd-open">
          {open.map((r, at) => {
            const def = cards.get(r.cardDefId);
            const order = fresh.indexOf(r);
            return (
              <li key={r.cardDefId} className={order >= 0 ? "sd-card fresh" : "sd-card"} style={{ "--i": Math.max(order, 0), "--at": at } as CSSProperties} title={cardTip(def)}>
                <span className="sd-flip">
                  <span className="sd-face">
                    <Face def={def} />
                  </span>
                  <span className="sd-back" />
                </span>
                <span className="sd-name">{def ? zhName(def) : r.missionId}</span>
              </li>
            );
          })}
        </ol>
      )}
      {settled.size === 0 && config && <p className="sd-hint">首关结束后翻 {config.drawAfterFirst} 张</p>}
    </div>
  );
}

/**
 * 开局时英雄方挑放进牌堆的支线（基础书的绿色正好全放，后端直接建堆，用不到这一步）。
 * 挑满 chooseCount 张才能确定；同一个盟友的牌只能挑一张，点另一张就换过去。指挥官方等着。
 */
export function SideDeckChoice(props: { book: Storybook; deck: SideDeckState; config: SideDeckConfig | null; cards: CardIndex; you: Seat; busy: boolean; onChoose: (cardDefIds: string[]) => void }) {
  const { book, deck, config, cards, you, busy, onChoose } = props;
  const [picked, setPicked] = useState<string[]>([]);
  if (you !== "p2")
    return (
      <section className="prep-panel">
        <p className="prep-wait">
          <span className="cp-live" />等{sideName(book, "p2")}挑支线
        </p>
      </section>
    );
  const options = deck.chooseOptions ?? [];
  const need = config?.chooseCount ?? 0;
  const ally = (id: string) => options.find((o) => o.cardDefId === id)?.allyKey ?? null;
  // 和已挑的某张同一个盟友：点了是换过去，不受“挑满了”的限制。
  const rival = (id: string) => {
    const key = ally(id);
    return key ? picked.find((x) => x !== id && ally(x) === key) : undefined;
  };
  const toggle = (id: string) =>
    setPicked((cur) => {
      if (cur.includes(id)) return cur.filter((x) => x !== id);
      const swap = rival(id);
      if (swap) return cur.map((x) => (x === swap ? id : x));
      return cur.length < need ? [...cur, id] : cur;
    });
  return (
    <section className="prep-panel sd-choose">
      <h3>
        挑支线<small>
          {picked.length}/{need}
        </small>
      </h3>
      <ul className="sd-options">
        {options.map((o) => {
          const def = cards.get(o.cardDefId);
          const on = picked.includes(o.cardDefId);
          return (
            <li key={o.cardDefId}>
              <button
                className="sd-option"
                aria-pressed={on}
                disabled={busy || (!on && picked.length >= need && !rival(o.cardDefId))}
                title={cardTip(def)}
                onClick={() => toggle(o.cardDefId)}
              >
                <span className="sd-face">
                  <Face def={def} />
                </span>
                <span className="sd-name">{def ? zhName(def) : o.missionId}</span>
              </button>
            </li>
          );
        })}
      </ul>
      <footer>
        <button className="primary" disabled={busy || picked.length !== need} onClick={() => onChoose(picked)}>
          放进牌堆
        </button>
      </footer>
    </section>
  );
}
