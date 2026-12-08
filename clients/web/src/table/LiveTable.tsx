import { useEffect, useRef, useState } from "react";
import { TableClient, type ConnectionState } from "../api/hub";
import { api } from "../api/rest";
import type { ContentPackage, TableView } from "../api/types";
import { getIdentity } from "../identity";
import type { Ping } from "./MapView";
import { Table, type TableActions } from "./Table";

/** 连上服务器的桌面：建连接、拿内容包，把推送来的 TableView 交给 Table 显示。 */
export function LiveTable({ roomId }: { roomId: string }) {
  const [view, setView] = useState<TableView | null>(null);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [connection, setConnection] = useState<ConnectionState>("connecting");
  const [failure, setFailure] = useState<string | null>(null);
  /** 进房被服务器拒绝的原因（房间已归档等），这时不再重连。 */
  const [refused, setRefused] = useState<string | null>(null);
  const [pings, setPings] = useState<Ping[]>([]);
  const clientRef = useRef<TableClient | null>(null);

  useEffect(() => {
    const { playerId, nickname } = getIdentity();
    const client = new TableClient(roomId, playerId, nickname || "玩家");
    clientRef.current = client;
    const offView = client.onView(setView);
    const offState = client.onState((s) => {
      setConnection(s);
      setRefused(client.failure);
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
      client.stop();
    };
  }, [roomId]);

  const packageId = view?.packageId;
  useEffect(() => {
    if (!packageId) return;
    api.package(packageId).then(setPkg, (e) => setFailure(`内容包读取失败：${e.message}`));
  }, [packageId]);

  if (failure) return <div className="center-note">{failure}</div>;
  if (!view && refused) return <div className="center-note"><Refused reason={refused} /></div>;
  if (!view || !pkg) return <div className="center-note muted">{connection === "reconnecting" ? "连不上服务器，正在重试…" : "连接中…"}</div>;

  const client = clientRef.current!;
  const actions: TableActions = {
    do: (op) => client.do(op),
    takeSeat: (seat) => client.takeSeat(seat),
    queryReach: (id, mp) => client.queryReach(id, mp),
    queryMeasure: (from, to) => client.queryMeasure(from, to),
    ping: (x, y) => void client.ping(x, y),
    chat: (text) => void client.chat(text),
  };
  return (
    <>
      <Table view={view} pkg={pkg} actions={actions} connection={connection} pings={pings} />
      {refused ? (
        <Refused reason={refused} />
      ) : (
        connection !== "online" && <div className="conn-note">连接断开，正在重新连接…</div>
      )}
    </>
  );
}

/** 进不了房间（房间已归档、身份无效）：说明原因，给回大厅的路。 */
function Refused({ reason }: { reason: string }) {
  return (
    <div className="conn-note refused" role="alert">
      {reason}
      <a href="#/">回大厅</a>
    </div>
  );
}
