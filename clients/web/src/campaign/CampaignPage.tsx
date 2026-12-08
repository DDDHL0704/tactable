import { useEffect, useRef, useState } from "react";
import { api } from "../api/rest";
import type { Campaign, CampaignSides, ContentPackage, Seat } from "../api/types";
import { origName, zhName } from "../table/labels";
import { campaignSeatLabel, cleanSides, SideEditor, sideChanges } from "./SideEditor";
import { Journey } from "./StoryCampaign";
import { useSeatPalette } from "./StoryParts";
import { sideName } from "./story";

/**
 * 战役存档页：两方资料（任务之间可以改）、开下一个任务、任务记录。
 * 任务进行中时资料只读，结算在桌面上做。
 * 按故事书走的战役，开任务的地方换成任务旅程，两方用书里的叫法。
 */
export function CampaignPage({ campaignId }: { campaignId: string }) {
  const [campaign, setCampaign] = useState<Campaign | null>(null);
  const [draft, setDraft] = useState<{ name: string; sides: CampaignSides } | null>(null);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [scenarioId, setScenarioId] = useState("");
  const [busy, setBusy] = useState(false);
  // 连点"开始任务"会建出两个房间；busy 要等重渲染，用 ref 当场挡住。
  const lock = useRef(false);
  // 只放出错信息；保存成功看按钮上的"已保存"。
  const [notice, setNotice] = useState<{ text: string; bad?: boolean } | null>(null);

  useEffect(() => {
    api.campaign(campaignId).then(
      (c) => {
        setCampaign(c);
        setDraft({ name: c.name, sides: c.sides });
        api.package(c.packageId).then((p) => {
          setPkg(p);
          setScenarioId(p.scenarios[0]?.id ?? "");
        }, (e) => setNotice({ text: e.message, bad: true }));
      },
      (e) => setNotice({ text: `读不到战役：${e.message}`, bad: true }),
    );
  }, [campaignId]);

  const book = campaign?.story ? (pkg?.storybooks?.find((b) => b.id === campaign.story!.storybookId) ?? null) : null;
  useSeatPalette(book);

  if (!campaign || !draft) return <div className="campaign-page">{notice ? <p className="error">{notice.text}</p> : <p className="muted">载入中…</p>}</div>;

  const active = campaign.activeRoomId !== null;
  const seatName = (seat: Seat) => (book ? sideName(book, seat) : campaignSeatLabel[seat]);
  const dirty = JSON.stringify(draft) !== JSON.stringify({ name: campaign.name, sides: campaign.sides });
  const scenarioName = (id: string) => {
    const s = pkg?.scenarios.find((x) => x.id === id);
    return s ? zhName(s) : id;
  };

  const guard = async (f: () => Promise<void>) => {
    if (lock.current) return;
    lock.current = true;
    setBusy(true);
    try {
      await f();
    } catch (e) {
      setNotice({ text: e instanceof Error ? e.message : String(e), bad: true });
    } finally {
      lock.current = false;
      setBusy(false);
    }
  };
  const save = () =>
    guard(async () => {
      const c = await api.saveCampaign(campaign.id, { name: draft.name.trim() || campaign.name, sides: cleanSides(draft.sides) });
      setCampaign(c);
      setDraft({ name: c.name, sides: c.sides });
      setNotice(null);
    });
  const start = (sid: string, missionId?: string) =>
    guard(async () => {
      // 没保存的资料先存上，任务开始时后端会记下这一刻的资料。
      if (dirty) await api.saveCampaign(campaign.id, { name: draft.name.trim() || campaign.name, sides: cleanSides(draft.sides) });
      const r = await api.createRoom({ name: `${draft.name.trim() || campaign.name} · ${scenarioName(sid)}`, mode: "campaign", packageId: campaign.packageId, scenarioId: sid, campaignId: campaign.id, missionId });
      location.hash = `#/room/${encodeURIComponent(r.roomId)}`;
    });
  const startMission = (missionId: string) => {
    const sid = book?.missions.find((m) => m.id === missionId)?.scenarioId;
    if (sid) void start(sid, missionId);
  };
  const abandon = () => {
    if (!confirm("放弃这次任务？房间会归档，存档资料保持任务开始时的样子。")) return;
    void guard(async () => {
      await api.archiveRoom(campaign.activeRoomId!);
      const c = await api.campaign(campaign.id);
      setCampaign(c);
      setDraft({ name: c.name, sides: c.sides });
    });
  };
  // 跳过失败（409 流程已推进、有房间在打、强制任务没清完；403 座位不对）：提示后端的原话，再按最新存档重画。
  const skip = (stepId: string) =>
    void guard(async () => {
      try {
        setCampaign(await api.skipStep(campaign.id, stepId));
        setNotice(null);
      } catch (e) {
        setCampaign(await api.campaign(campaign.id));
        throw e;
      }
    });
  const registerChoices = (missionIds: string[]) =>
    void guard(async () => {
      const c = await api.sideChoices(campaign.id, missionIds);
      setCampaign(c);
    });
  const remove = () => {
    if (!confirm(`删除战役「${campaign.name}」和全部任务记录？删掉后找不回来。`)) return;
    void guard(async () => {
      await api.deleteCampaign(campaign.id);
      location.hash = "#/";
    });
  };

  return (
    <div className="campaign-page">
      <header className="cp-bar">
        <a className="ed-back" href="#/" title="回大厅" onClick={(e) => dirty && !confirm("还有没保存的改动，确定离开？") && e.preventDefault()}>
          ←
        </a>
        <input className="ed-title" value={draft.name} maxLength={40} disabled={active} onChange={(e) => setDraft({ ...draft, name: e.target.value })} />
        <span className="spacer" />
        {notice && <span className={notice.bad ? "cp-notice bad" : "cp-notice"}>{notice.text}</span>}
        {!active && (
          <button className="primary" disabled={!dirty || busy} onClick={() => void save()}>
            {dirty ? "保存" : "已保存"}
          </button>
        )}
      </header>

      {/* 按故事书走的战役等内容包读到再画星图，免得先闪出自由开任务的选择框。 */}
      {campaign.story ? (
        book && (
        <Journey
          book={book}
          progress={campaign.story}
          pkg={pkg}
          activeRoomId={campaign.activeRoomId}
          busy={busy}
          onStart={startMission}
          onAbandon={abandon}
          onChoices={registerChoices}
          onSkip={skip}
        />
        )
      ) : (
        <section className="cp-mission">
          {active ? (
            <>
              <span className="cp-live" />
              <span>任务进行中</span>
              <span className="spacer" />
              <button className="ghost" disabled={busy} onClick={abandon}>
                放弃任务
              </button>
              <a className="button primary" href={`#/room/${encodeURIComponent(campaign.activeRoomId!)}`}>
                回到任务
              </a>
            </>
          ) : (
            <>
              {pkg && pkg.scenarios.length > 0 ? (
                <select value={scenarioId} onChange={(e) => setScenarioId(e.target.value)}>
                  {pkg.scenarios.map((s) => (
                    <option key={s.id} value={s.id} title={origName(s)}>
                      {zhName(s)}
                    </option>
                  ))}
                </select>
              ) : (
                <span className="muted">内容包里还没有场景</span>
              )}
              <button className="primary" disabled={busy || !scenarioId} onClick={() => void start(scenarioId)}>
                开始任务
              </button>
            </>
          )}
        </section>
      )}

      <div className="cp-sides">
        {(["p1", "p2"] as Seat[]).map((seat) => (
          <section key={seat} className={`cp-side ${seat}`}>
            <h3>{seatName(seat)}</h3>
            <SideEditor side={draft.sides[seat]} readOnly={active} onChange={(s) => setDraft({ ...draft, sides: { ...draft.sides, [seat]: s } })} />
          </section>
        ))}
      </div>

      {campaign.tasks.length > 0 && (
        <section className="cp-history">
          <h3>任务记录</h3>
          <ol>
            {[...campaign.tasks].reverse().map((t) => (
              <li key={t.roomId} className={t.status}>
                <header>
                  <strong>{scenarioName(t.scenarioId)}</strong>
                  <span className="muted">{new Date(t.endedAt).toLocaleString("zh-CN", { month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit" })}</span>
                  {t.status === "abandoned" && <span className="cp-tag">放弃</span>}
                  {t.status === "settled" && t.winner && <span className={`cp-tag ${t.winner}`}>{seatName(t.winner)}胜</span>}
                </header>
                {t.notes && <p>{t.notes}</p>}
                {t.status === "settled" &&
                  (["p1", "p2"] as Seat[]).map((seat) => {
                    const changes = sideChanges(t.before[seat], t.after[seat]);
                    return changes.length ? (
                      <p key={seat} className={`cp-changes ${seat}`}>
                        <b>{seatName(seat)}</b>
                        {changes.join("，")}
                      </p>
                    ) : null;
                  })}
              </li>
            ))}
          </ol>
        </section>
      )}

      {!active && (
        <button className="ghost cp-delete" disabled={busy} onClick={remove}>
          删除战役
        </button>
      )}
    </div>
  );
}
