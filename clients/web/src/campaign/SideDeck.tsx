// 战役支线牌堆：出战英雄的个人支线、英雄方挑的、随机抽的洗成一堆，首关结算后翻几张，之后每打完一场翻开的支线再翻。
// 英雄方只能在翻开的里面挑。建堆、翻牌都由后端做，这里只显示牌堆和翻开的牌，以及英雄方挑牌的那一步。

import { useEffect, useRef, useState, type CSSProperties } from "react";
import { assetUrl } from "../api/rest";
import type { CardDef, Seat } from "../api/types";
import { zhName } from "../table/labels";
import { useCardLook } from "./cardLook";
import type { CardIndex } from "./Preparation";
import type { CampaignStory, SideDeckCard, SideDeckConfig, SideDeckState } from "./story";

/** 卡图，没有图时写牌名。 */
function Face({ def }: { def: CardDef | undefined }) {
  return def?.image ? <img src={assetUrl(def.image)} alt="" loading="lazy" draggable={false} /> : <b>{def ? zhName(def) : "?"}</b>;
}

// 本机记下每个战役看过哪些翻开的牌，新翻开的只揭示一次，刷新不再播。
const readSeen = (key: string) => new Set<string>(JSON.parse(localStorage.getItem(key) ?? "[]"));

/**
 * 星图下面的支线牌堆：左边牌背写着还剩几张，右边并排翻开的、还没打的支线。
 * 打过的支线从这里拿走（星图和任务记录里有）。首关前牌都没翻，写一句首关后翻几张。
 * 书里另有威胁任务牌堆时（#1204）接在后面，用指挥官方的颜色；没打掉之前归指挥官方的奖励牌叠在那张任务牌的角上。
 */
export function SideDeckStrip(props: { campaignId: string; deck: SideDeckState; config: SideDeckConfig | null; progress: CampaignStory; cards: CardIndex }) {
  const { campaignId, deck, config, progress, cards } = props;
  const settled = new Set(progress.played.filter((p) => p.status === "settled").map((p) => p.missionId));
  const shared = { settled, cards };
  return (
    <div className="sd-strip">
      <Pile {...shared} seat="p2" seenKey={`side-seen:${campaignId}`} revealed={deck.revealed} remaining={deck.remaining} drawFirst={config?.drawAfterFirst} />
      {deck.threat && (
        <Pile {...shared} seat="p1" seenKey={`threat-seen:${campaignId}`} revealed={deck.threat.revealed} remaining={deck.threat.remaining} drawFirst={config?.threat?.drawAfterFirst} />
      )}
    </div>
  );
}

/** 一叠牌和它翻开的牌。新翻开的从背面翻过来；看过的记在本机，同一台设备只揭示一次。 */
function Pile(props: {
  seat: Seat;
  seenKey: string;
  revealed: (SideDeckCard & { rewardCardDefId?: string })[];
  remaining: number;
  drawFirst: number | undefined;
  settled: Set<string>;
  cards: CardIndex;
}) {
  const { seat, seenKey, revealed, remaining, drawFirst, settled, cards } = props;
  // 只在打开页面时读一次：这次页面上新出现的牌整段都算新的，动画跑完也不改类名，免得重渲染时重播。
  const seen = useRef<Set<string> | null>(null);
  seen.current ??= readSeen(seenKey);
  const ids = revealed.map((r) => r.cardDefId);
  const idsKey = ids.join(",");
  useEffect(() => {
    if (ids.some((id) => !seen.current!.has(id))) localStorage.setItem(seenKey, JSON.stringify(ids));
  }, [seenKey, idsKey]); // idsKey 就是 ids，变了才写

  const { look, layer } = useCardLook(seat);
  const open = revealed.filter((r) => !settled.has(r.missionId));
  const fresh = open.filter((r) => !seen.current!.has(r.cardDefId));
  return (
    <div className={`sd-group ${seat}`}>
      <div className={remaining ? "sd-pile" : "sd-pile empty"} title={`牌堆还剩 ${remaining} 张`}>
        <span className="sd-back" />
        <b>{remaining}</b>
      </div>
      {open.length > 0 && (
        <ol className="sd-open">
          {open.map((r, at) => {
            const def = cards.get(r.cardDefId);
            const reward = r.rewardCardDefId ? cards.get(r.rewardCardDefId) : undefined;
            const order = fresh.indexOf(r);
            return (
              <li key={r.cardDefId} className={order >= 0 ? "sd-card fresh" : "sd-card"} style={{ "--i": Math.max(order, 0), "--at": at } as CSSProperties}>
                <span className="sd-flip" {...look(r.cardDefId, def)}>
                  <span className="sd-face">
                    <Face def={def} />
                  </span>
                  <span className="sd-back" />
                </span>
                {reward && (
                  <span className="sd-face sd-reward" {...look(`${r.cardDefId}/${reward.id}`, reward)}>
                    <Face def={reward} />
                  </span>
                )}
                <span className="sd-name">{def ? zhName(def) : r.missionId}</span>
              </li>
            );
          })}
        </ol>
      )}
      {settled.size === 0 && drawFirst !== undefined && <p className="sd-hint">首关结束后翻 {drawFirst} 张</p>}
      {layer}
    </div>
  );
}

/** 牌多到一屏摆不下时才给搜索框。 */
const SEARCH_FROM = 12;

/**
 * 开局时英雄方挑放进牌堆的支线（基础书的绿色正好全放，后端直接建堆，用不到这一步）。
 * 左边摆候选，右边放大看指着的那张和它的中文，底下是已经挑的几格，点格子拿掉。候选加上各盟友包的牌能有几十张，多了能搜。
 * 窄屏上只摆小牌，点一张才放大盖上来，在大牌下面选上或拿掉；点别处收起。
 * 挑满 chooseCount 张才能确定；同一个盟友的牌只能挑一张，点另一张就换过去。只给英雄方放，指挥官方在星图的下一站上看到在等谁。
 */
export function SideDeckChoice(props: { deck: SideDeckState; config: SideDeckConfig | null; cards: CardIndex; busy: boolean; onChoose: (cardDefIds: string[]) => void }) {
  const { deck, config, cards, busy, onChoose } = props;
  const [picked, setPicked] = useState<string[]>([]);
  const [query, setQuery] = useState("");
  const all = deck.chooseOptions ?? [];
  const [look, setLook] = useState<string | null>(null);
  const [zoomed, setZoomed] = useState(false);
  const need = config?.chooseCount ?? 0;
  const ally = (id: string) => all.find((o) => o.cardDefId === id)?.allyKey ?? null;
  // 同一个盟友的几张排在一起，好比较。
  const first = (key: string) => all.findIndex((o) => o.allyKey === key);
  const options = all
    .map((o, at) => ({ ...o, def: cards.get(o.cardDefId), at: o.allyKey ? first(o.allyKey) : at }))
    .sort((a, b) => a.at - b.at);
  const name = (id: string) => {
    const def = cards.get(id);
    return def ? zhName(def) : (all.find((o) => o.cardDefId === id)?.missionId ?? id);
  };
  // 牌名、地点、奖励的盟友都写在牌上，搜哪样都行。
  const word = query.trim().toLowerCase();
  const shown = word ? options.filter((o) => [name(o.cardDefId), o.def?.name, o.def?.textZh].some((t) => t?.toLowerCase().includes(word))) : options;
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
  const lookId = shown.some((o) => o.cardDefId === look) || picked.includes(look ?? "") ? look! : shown[0]?.cardDefId;
  const lookDef = lookId ? cards.get(lookId) : undefined;
  const pick = (id: string) => {
    if (!matchMedia("(max-width: 900px)").matches) return toggle(id);
    setLook(id);
    setZoomed(true);
  };
  const full = (id: string) => picked.length >= need && !picked.includes(id) && !rival(id);
  return (
    <section className="prep-panel sd-choose">
      <header>
        <h3>挑支线</h3>
        {all.length > SEARCH_FROM && <input type="search" aria-label="搜支线" placeholder="牌名、地点、盟友" value={query} onChange={(e) => setQuery(e.target.value)} />}
      </header>
      <div className="sd-choose-body">
        <ul className="sd-options">
          {shown.map((o) => {
            const id = o.cardDefId;
            const on = picked.includes(id);
            const swap = on ? undefined : rival(id);
            return (
              // 挑满后其余的牌选不上，但还能看。
              <li key={id} onPointerEnter={() => setLook(id)}>
                <button className="sd-option" aria-pressed={on} aria-disabled={full(id)} disabled={busy} onFocus={() => setLook(id)} onClick={() => pick(id)}>
                  <span className="sd-face">
                    <Face def={o.def} />
                  </span>
                  <span className="sd-name">{name(id)}</span>
                  {swap && <small>同一名盟友，换掉「{name(swap)}」</small>}
                </button>
              </li>
            );
          })}
        </ul>
        {lookId && (
          <aside className={zoomed ? "sd-look zoomed" : "sd-look"} onClick={() => setZoomed(false)}>
            <span className="sd-face">
              <Face def={lookDef} />
            </span>
            <h4>{name(lookId)}</h4>
            {lookDef?.textZh && <p>{lookDef.textZh.trim()}</p>}
            <button className="primary sd-take" disabled={busy || full(lookId)} onClick={() => toggle(lookId)}>
              {picked.includes(lookId) ? "拿掉" : rival(lookId) ? `换下「${name(rival(lookId)!)}」` : full(lookId) ? "已经挑满" : "选上"}
            </button>
          </aside>
        )}
      </div>
      <footer>
        <ol className="sd-picked">
          {Array.from({ length: need }, (_, i) => picked[i]).map((id, i) => (
            <li key={i}>
              {id && (
                <button title={`拿掉${name(id)}`} disabled={busy} onPointerEnter={() => setLook(id)} onClick={() => pick(id)}>
                  <span className="sd-face">
                    <Face def={cards.get(id)} />
                  </span>
                  <span>{name(id)}</span>
                </button>
              )}
            </li>
          ))}
        </ol>
        <button className="primary" disabled={busy || picked.length !== need} onClick={() => onChoose(picked)}>
          放进牌堆 {picked.length}/{need}
        </button>
      </footer>
    </section>
  );
}
