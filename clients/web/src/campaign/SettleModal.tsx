import { useEffect, useState } from "react";
import { api } from "../api/rest";
import type { Campaign, CampaignSide, CampaignSides, CardDef, Seat, UnitDef } from "../api/types";
import { cardIndex, GrantList, ledgerSide, needsHero, plainSide, withLedger } from "./Preparation";
import { campaignSeatLabel, cleanSides, SideEditor } from "./SideEditor";
import { RewardMath } from "./StoryParts";
import { earnedLines, type CampaignHero, type ResourceAmount, type ResourceGrant, type RewardPreview, type RewardRecipient } from "./story";

/** 结算时一起提交的奖励去向和改过的金额（契约第 12 节），没有这些项时为空。 */
export type Recipients = { cardRecipients?: RewardRecipient[]; resourceRecipients?: RewardRecipient[]; resourceAmounts?: ResourceAmount[] };

/**
 * 余额行加上改过的奖励金额：预填的余额已经算进了原金额（不用选人的那些），改了多少就在对应那一行上加减多少，
 * 和服务器确认时的算法一样。要选人的奖励去向还没定，不在这里算。
 */
function withEdits(side: CampaignSide, seat: Seat, grants: ResourceGrant[], amounts: Record<string, number>): CampaignSide {
  let values = side.values;
  for (const g of grants) {
    const edited = amounts[g.id];
    if (g.seat !== seat || g.deferred || g.chooseHero || edited === undefined || edited === g.amount) continue;
    values = values.map((v) => (v.resource === g.resource && (v.heroId ?? null) === (g.heroId ?? null) ? { ...v, value: v.value + edited - g.amount } : v));
  }
  return { ...side, values };
}

/**
 * 任务结算：从存档当前资料出发，双方商量着改成任务后的样子，一次提交。
 * 结算后这一局桌面只读，所以提交前再确认一次。
 * 按剧本打完的任务带后端算好的预填（preview.sides 是结算后的完整资料），直接放进来，双方看过再提交；
 * preview.notes 是要玩家自己定的事，列在备注上面。seatNames 换成故事书里的两方叫法。
 *
 * 提交时带草稿依据的存档版本：有预填用预填算出时的版本，否则用读到的存档（桌面上的版本兜底）。存档在这期间被别处改过，
 * 服务器拒绝并给最新存档：弹窗上方列出现在存的，草稿原样留着，版本换成新的，玩家核对后再交。
 * 两人都开着结算、对方先交了（settled）：这一局已经结算完，弹窗换成存下的结果，草稿只读留着对照，不能再交。
 *
 * 启用整备的存档：余额行由服务器按奖励记账，弹窗里只读；预填带的发牌、加余额逐项列出，
 * 只给本次领取的个人奖励选英雄，选齐了才能交。
 */
export function SettleModal({ campaignId, version: openedAt, preview, seatNames, settled, cards: cardDefs, units = [], perCrate, onSettle, onClose }: {
  campaignId: string;
  version?: number;
  /** 房间已经结算（多半是对方先交了）。 */
  settled?: boolean;
  preview?: RewardPreview | null;
  seatNames?: Record<Seat, string>;
  /** 内容包的卡，奖励里的牌显示名字用。 */
  cards?: CardDef[];
  /** 内容包的单位，永久取得的单位（#862）显示名字用。 */
  units?: UnitDef[];
  /** 每个补给箱给多少信用点（故事书的补给配置），补给箱那项写出箱数用。 */
  perCrate?: number;
  onSettle: (sides: CampaignSides, notes: string | null, version: number | undefined, recipients: Recipients) => Promise<{ error: string; latest?: Campaign } | null>;
  onClose: () => void;
}) {
  const [sides, setSides] = useState<CampaignSides | null>(null);
  const [notes, setNotes] = useState("");
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [version, setVersion] = useState(preview?.campaignVersion ?? openedAt);
  const [latest, setLatest] = useState<Campaign | null>(null);
  const cardGrants = preview?.cardGrants ?? [];
  const resourceGrants = preview?.resourceGrants ?? [];
  const [picks, setPicks] = useState<Record<string, string>>({});
  const [amounts, setAmounts] = useState<Record<string, number>>({});
  // 选英雄、显示发给哪位英雄要英雄名单，桌面上没有，读一次存档拿；只有团队奖励（比如补给箱）时用不着。
  const [heroes, setHeroes] = useState<CampaignHero[] | null>(null);
  const grants = [...cardGrants, ...resourceGrants];
  const needHeroes = grants.some((g) => needsHero(g) || (!g.deferred && g.heroId));
  useEffect(() => {
    if (needHeroes) api.campaign(campaignId).then((c) => setHeroes(c.story?.heroes ?? []), (e) => setFailure(e.message));
  }, [needHeroes, campaignId]);
  const unpicked = grants.some((g) => needsHero(g) && !picks[g.id]);

  useEffect(() => {
    if (preview) setSides(structuredClone(preview.sides));
    else
      api.campaign(campaignId).then(
        (c) => {
          setSides(c.sides);
          if (c.version !== undefined) setVersion(c.version);
        },
        (e) => setFailure(e.message),
      );
    // 只在打开时预填一次，之后以弹窗里的修改为准。
  }, [campaignId]);
  // 对方先结算了：读一次存下的结果放在上面。
  useEffect(() => {
    if (settled) api.campaign(campaignId).then(setLatest, (e) => setFailure(e.message));
  }, [settled, campaignId]);

  const submit = async () => {
    if (!sides || !confirm("结算后这一局桌面就不能再操作了，确定结算？")) return;
    setBusy(true);
    // 预填更新后，已延后的奖励即使之前选过人，也不随这次结算提交。
    const to = (items: typeof grants) => items.filter(needsHero).map((g) => ({ grantId: g.id, heroId: picks[g.id] }));
    const cardRecipients = to(cardGrants);
    const resourceRecipients = to(resourceGrants);
    const resourceAmounts = resourceGrants.filter((g) => !g.deferred && g.editable && amounts[g.id] !== undefined && amounts[g.id] !== g.amount).map((g) => ({ grantId: g.id, amount: amounts[g.id] }));
    const r = await onSettle(cleanSides(sides), notes.trim() || null, version, {
      ...(cardRecipients.length ? { cardRecipients } : {}),
      ...(resourceRecipients.length ? { resourceRecipients } : {}),
      ...(resourceAmounts.length ? { resourceAmounts } : {}),
    });
    setBusy(false);
    if (!r) return onClose();
    // 版本冲突由上面“存档刚被改过”那段说明，不再重复后端的话；别的错误（比如任务已结算）照原话显示。
    setFailure(r.latest ? null : r.error);
    if (r.latest) {
      setLatest(r.latest);
      setVersion(r.latest.version);
    }
  };

  const seatName = (seat: Seat) => seatNames?.[seat] ?? campaignSeatLabel[seat];
  const earned = earnedLines(preview?.earnedVillainUnitDefIds, units);
  // 直接入账的资源已经算进双方余额，去向列表只留奖励牌、延后的和能改数的（补给箱）。
  const grantList = (cardItems: typeof cardGrants, resourceItems: typeof resourceGrants) =>
    cardItems.length + resourceItems.length > 0 && (
      <GrantList
        cardGrants={cardItems}
        resourceGrants={resourceItems}
        heroes={heroes}
        cards={cardIndex(cardDefs)}
        seatName={seatName}
        picks={picks}
        readOnly={settled}
        onPick={(grantId, heroId) => setPicks((p) => ({ ...p, [grantId]: heroId }))}
        amounts={amounts}
        onAmount={(grantId, amount) => setAmounts((a) => ({ ...a, [grantId]: amount }))}
        perCrate={perCrate}
      />
    );
  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="settle-modal" onClick={(e) => e.stopPropagation()}>
        {latest && (
          <section className="settle-saved">
            <p>{settled ? "这个任务已经结算了，上面是存下的结果；和下面的草稿对不上的，回战役页改。" : "存档刚被改过，这是现在存的。下面的草稿没动，核对后再结算。"}</p>
            <div className="cp-sides">
              {(["p1", "p2"] as Seat[]).map((seat) => (
                <section key={seat} className={`cp-side ${seat}`}>
                  <h3>{seatName(seat)}</h3>
                  <SideEditor side={latest.sides[seat]} onChange={() => {}} readOnly />
                </section>
              ))}
            </div>
          </section>
        )}
        {/* 要选英雄的排在最上面：不选完不能结算。 */}
        {grantList(cardGrants.filter(needsHero), resourceGrants.filter(needsHero))}
        <div className="cp-sides">
          {sides &&
            (["p1", "p2"] as Seat[]).map((seat) => (
              <section key={seat} className={`cp-side ${seat}`}>
                <h3>{seatName(seat)}</h3>
                {/* 余额行只读：结算时服务器按奖励记账，这里改了也不算。 */}
                {sides[seat].values.some((v) => v.resource) && <SideEditor side={ledgerSide(withEdits(sides[seat], seat, resourceGrants, amounts))} onChange={() => {}} readOnly />}
                <SideEditor side={plainSide(sides[seat])} readOnly={settled} onChange={(s) => setSides({ ...sides, [seat]: withLedger(s, sides[seat]) })} />
                {/* 永久取得的单位（#862）由服务器在结算时入账，这里只列出来，不能改。 */}
                {seat === "p1" && earned.length > 0 && (
                  <ul className="settle-earned">
                    {earned.map((e) => (
                      <li key={e.label}>
                        <span>{e.label}</span>
                        <b>{e.delta}</b>
                      </li>
                    ))}
                  </ul>
                )}
              </section>
            ))}
        </div>
        {grantList(cardGrants.filter((g) => !needsHero(g)), resourceGrants.filter((g) => !needsHero(g) && (g.deferred || g.editable)))}
        <RewardMath items={preview?.calculations} />
        {preview?.notes && preview.notes.length > 0 && (
          <ul className="settle-notes">
            {preview.notes.map((n, i) => (
              <li key={i}>{n}</li>
            ))}
          </ul>
        )}
        {!settled && <textarea rows={2} placeholder="备注（记进战役历史，可不填）" value={notes} maxLength={500} onChange={(e) => setNotes(e.target.value)} />}
        <footer>
          {failure && <span className="error">{failure}</span>}
          <span className="spacer" />
          <button onClick={onClose}>{settled ? "关闭" : "取消"}</button>
          {!settled && (
            <button className="primary" disabled={!sides || busy || unpicked} title={unpicked ? undefined : "把这局结果记进战役存档，之后桌面不能再操作"} onClick={() => void submit()}>
              {unpicked ? "先选领奖的英雄" : "结算任务"}
            </button>
          )}
        </footer>
      </div>
    </div>
  );
}
