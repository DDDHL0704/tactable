import { useEffect, useState } from "react";
import { api } from "../api/rest";
import type { Campaign, CampaignSides, Seat } from "../api/types";
import { campaignSeatLabel, cleanSides, SideEditor } from "./SideEditor";
import type { RewardPreview } from "./story";

/**
 * 任务结算：从存档当前资料出发，双方商量着改成任务后的样子，一次提交。
 * 结算后这一局桌面只读，所以提交前再确认一次。
 * 按剧本打完的任务带后端算好的预填（preview.sides 是结算后的完整资料），直接放进来，双方看过再提交；
 * preview.notes 是要玩家自己定的事，列在备注上面。seatNames 换成故事书里的两方叫法。
 *
 * 提交时带草稿依据的存档版本：有预填用预填算出时的版本，否则用读到的存档（桌面上的版本兜底）。存档在这期间被别处改过，
 * 服务器拒绝并给最新存档：弹窗上方列出现在存的，草稿原样留着，版本换成新的，玩家核对后再交。
 */
export function SettleModal({ campaignId, version: openedAt, preview, seatNames, onSettle, onClose }: {
  campaignId: string;
  version?: number;
  preview?: RewardPreview | null;
  seatNames?: Record<Seat, string>;
  onSettle: (sides: CampaignSides, notes: string | null, version: number | undefined) => Promise<{ error: string; latest?: Campaign } | null>;
  onClose: () => void;
}) {
  const [sides, setSides] = useState<CampaignSides | null>(null);
  const [notes, setNotes] = useState("");
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [version, setVersion] = useState(preview?.campaignVersion ?? openedAt);
  const [latest, setLatest] = useState<Campaign | null>(null);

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

  const submit = async () => {
    if (!sides || !confirm("结算后这一局桌面就不能再操作了，确定结算？")) return;
    setBusy(true);
    const r = await onSettle(cleanSides(sides), notes.trim() || null, version);
    setBusy(false);
    if (!r) return onClose();
    setFailure(r.error);
    if (r.latest) {
      setLatest(r.latest);
      setVersion(r.latest.version);
    }
  };

  const seatName = (seat: Seat) => seatNames?.[seat] ?? campaignSeatLabel[seat];
  return (
    <div className="modal-backdrop" onClick={onClose}>
      <div className="settle-modal" onClick={(e) => e.stopPropagation()}>
        {latest && (
          <section className="settle-saved">
            <p>存档刚被改过，这是现在存的。下面的草稿没动，核对后再结算。</p>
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
        <div className="cp-sides">
          {sides &&
            (["p1", "p2"] as Seat[]).map((seat) => (
              <section key={seat} className={`cp-side ${seat}`}>
                <h3>{seatName(seat)}</h3>
                <SideEditor side={sides[seat]} onChange={(s) => setSides({ ...sides, [seat]: s })} />
              </section>
            ))}
        </div>
        {preview?.notes && preview.notes.length > 0 && (
          <ul className="settle-notes">
            {preview.notes.map((n, i) => (
              <li key={i}>{n}</li>
            ))}
          </ul>
        )}
        <textarea rows={2} placeholder="备注" value={notes} maxLength={500} onChange={(e) => setNotes(e.target.value)} />
        <footer>
          {failure && !latest && <span className="error">{failure}</span>}
          <span className="spacer" />
          <button onClick={onClose}>取消</button>
          <button className="primary" disabled={!sides || busy} onClick={() => void submit()}>
            结算任务
          </button>
        </footer>
      </div>
    </div>
  );
}
