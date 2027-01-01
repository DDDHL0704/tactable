import { useEffect, useRef, useState } from "react";
import { TableClient, type ConnectionState } from "../api/hub";
import { stepping } from "../api/once";
import { api } from "../api/rest";
import type { ContentPackage, Watching } from "../api/types";
import { getIdentity } from "../identity";
import { reviewFailed } from "../campaign/CampaignPage";
import { goSeat } from "../campaign/recovery";
import { SeatMoved } from "../campaign/SeatCode";
import type { Ping } from "./MapView";
import { dimPressed, watchPresses } from "./pressed";
import { usePurse } from "./purse";
import { caughtUp, useFollow } from "./useFollow";
import { Table, type TableActions } from "./Table";

/** 席位换到别的设备后整桌卸掉：桌面、待选、没发完的操作都不留。输码坐回来再从头进房。 */
export function LiveTable(props: { roomId: string; reviewOf?: string }) {
  const [moved, setMoved] = useState<string | null>(null);
  if (moved) return <SeatMoved campaignId={moved} onSeated={(r) => goSeat(r) || setMoved(null)} />;
  return <Desk {...props} onMoved={setMoved} />;
}

/**
 * 连上服务器的桌面：建连接、拿内容包，把推送来的 TableView 交给 Table 显示。
 * 内容包读房间开局时的快照（#667），部署费用、卡牌、资源都按开局那一份；方案这类按包编号存的入口用快照里的包编号，照旧对得上。
 * reviewOf 是从哪个战役存档的任务记录来回看的（#664）：进房被拒（房间已归档、找不到）就带着原因回那条记录。
 */
function Desk({ roomId, reviewOf, onMoved }: { roomId: string; reviewOf?: string; onMoved: (campaignId: string) => void }) {
  const { follow, push, link } = useFollow();
  const view = follow?.view ?? null;
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [connection, setConnection] = useState<ConnectionState>("connecting");
  const [failure, setFailure] = useState<string | null>(null);
  /** 进房被服务器拒绝的原因（房间已归档等），这时不再重连。 */
  const [refused, setRefused] = useState<string | null>(null);
  /** 在房里时房间被归档了（#668）。 */
  const [archived, setArchived] = useState(false);
  const [pings, setPings] = useState<Ping[]>([]);
  const [foeWatching, setFoeWatching] = useState<Watching | null>(null);
  const clientRef = useRef<TableClient | null>(null);

  useEffect(() => {
    const { playerId, nickname } = getIdentity();
    const client = new TableClient(roomId, playerId, nickname || "玩家");
    clientRef.current = client;
    const offView = client.onView(push);
    // 一闪而过的不写，免得顶上那句跟着跳；看完了马上收。
    let foeTimer = 0;
    const sawFoe = (w: Watching | null) => {
      clearTimeout(foeTimer);
      if (w) foeTimer = window.setTimeout(() => setFoeWatching(w), 700);
      else setFoeWatching(null);
    };
    const offWatching = client.onWatching(sawFoe);
    const offState = client.onState((s) => {
      if (client.transferred) return onMoved(client.transferred);
      setConnection(s);
      link(s === "online");
      if (s === "reconnecting") sawFoe(null);
      setRefused(client.failure);
      setArchived(client.archived);
    });
    let pingId = 0;
    const offPing = client.onPing((p) => {
      const id = ++pingId;
      setPings((list) => [...list, { id, ...p }]);
      setTimeout(() => setPings((list) => list.filter((x) => x.id !== id)), 2200);
    });
    client.start();
    return () => {
      offView();
      offState();
      offPing();
      offWatching();
      clearTimeout(foeTimer);
      client.stop();
    };
  }, [roomId]);

  useEffect(watchPresses, []);
  const purse = usePurse(view);

  useEffect(() => {
    if (!reviewOf || view || !refused) return;
    reviewFailed(reviewOf, roomId, refused);
    // 用 replace：浏览器后退不会再回到这个进不去的房间。
    location.replace(`#/campaign/${encodeURIComponent(reviewOf)}`);
  }, [reviewOf, view, refused, roomId]);

  // 内容包和进房同时开始，不等第一份桌面：两边各要一会儿，一前一后就白等一段。
  // 进不去的房间快照也是 404，下面先看拒绝原因，进了房才把读包失败当回事。
  // 读失败（多半是网络）不算死局（#904）：进了房、重连回来自动再读一次，也能手动点重试。
  const entered = view !== null;
  const [pkgTry, setPkgTry] = useState(0);
  useEffect(() => {
    let live = true;
    setFailure(null);
    api.roomPackage(roomId).then(
      (p) => live && setPkg(p),
      (e) => {
        if (!live) return;
        console.warn(`[tactable] 房间 ${roomId} 内容包读取失败（第 ${pkgTry + 1} 次）：${e.message}`);
        setFailure(`内容包读取失败：${e.message}`);
      },
    );
    return () => {
      live = false;
    };
  }, [roomId, pkgTry]);
  const online = connection === "online";
  useEffect(() => {
    if (entered && online && failure) setPkgTry((n) => n + 1);
    // 只在进了房、重新连上时触发，失败本身不触发，免得断网时连着重试。
  }, [entered, online]);

  if (!view && refused) return <div className="center-note"><Refused reason={refused} /></div>;
  // 第一次还没连稳时先不报：连稳了上面会自己再读一次。
  if (view && failure && connection !== "connecting")
    return (
      <div className="center-note">
        <span className="load-fail">
          {failure}
          <button onClick={() => setPkgTry((n) => n + 1)}>
            重试
          </button>
        </span>
      </div>
    );
  if (!view || !pkg) return <div className="center-note muted">{connection === "reconnecting" ? "连不上服务器，正在重试…" : "连接中…"}</div>;

  const client = clientRef.current!;
  const actions: TableActions = {
    do: (op) => {
      // 键几时再亮从点下去这一刻算起，往返也在里面。
      follow?.tap();
      const reply = caughtUp(follow, (o) => client.do(o))(op);
      void reply.then((r) => r.ok || follow?.tap(false), () => follow?.tap(false));
      if (!stepping(op)) dimPressed(reply);
      return reply;
    },
    takeSeat: (seat) => client.takeSeat(seat),
    queryReach: (id, mp) => client.queryReach(id, mp),
    queryMeasure: (from, to) => client.queryMeasure(from, to),
    queryCommandPlays: (plays) => client.queryCommandPlays(plays),
    queryAttackPreview: (request) => client.queryAttackPreview(request),
    querySurgePreview: (request) => client.querySurgePreview(request),
    queryLanding: (figureId, x, y) => client.queryLanding(figureId, x, y),
    queryRoute: (ask) => client.queryRoute(ask),
    queryTargetReason: (ask) => client.queryTargetReason(ask),
    queryInteractionPreview: (request) => client.queryInteractionPreview(request),
    ping: (x, y) => void client.ping(x, y),
    chat: (text) => void client.chat(text),
    watching: (w) => client.watching(w),
  };
  return (
    <>
      <Table view={view} follow={follow} pkg={pkg} actions={actions} connection={connection} pings={pings} purse={purse} foeWatching={foeWatching} />
      {archived ? (
        <Refused reason={view.campaignId ? "任务已归档" : "对局已归档"} campaignId={view.campaignId} />
      ) : refused ? (
        <Refused reason={refused} />
      ) : (
        connection !== "online" && <div className="conn-note">连接断开，正在重新连接…</div>
      )}
    </>
  );
}

/** 进不了房间（房间已归档、身份无效）或在房里时被归档（#668）：说明原因，给回去的路；战役任务先给回存档。 */
function Refused({ reason, campaignId }: { reason: string; campaignId?: string }) {
  return (
    <div className="conn-note refused" role="alert">
      {reason}
      {campaignId && <a href={`#/campaign/${encodeURIComponent(campaignId)}`}>回到战役</a>}
      <a href="#/">回大厅</a>
    </div>
  );
}
