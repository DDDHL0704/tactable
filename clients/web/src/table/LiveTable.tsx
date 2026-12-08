import { useEffect, useRef, useState } from "react";
import { TableClient, type ConnectionState } from "../api/hub";
import { api } from "../api/rest";
import type { ContentPackage, TableView } from "../api/types";
import { StoryLayer } from "../campaign/StoryLayer";
import { getIdentity } from "../identity";
import type { Ping } from "./MapView";
import { Table, type TableActions } from "./Table";

/** 连上服务器的桌面：建连接、拿内容包，把推送来的 TableView 交给 Table 显示。 */
export function LiveTable({ roomId }: { roomId: string }) {
  const [view, setView] = useState<TableView | null>(null);
  const [pkg, setPkg] = useState<ContentPackage | null>(null);
  const [connection, setConnection] = useState<ConnectionState>("connecting");
  const [failure, setFailure] = useState<string | null>(null);
  const [pings, setPings] = useState<Ping[]>([]);
  const clientRef = useRef<TableClient | null>(null);

  useEffect(() => {
    const { playerId, nickname } = getIdentity();
    const client = new TableClient(roomId, playerId, nickname || "玩家");
    clientRef.current = client;
    const offView = client.onView(setView);
    const offState = client.onState(setConnection);
    let pingId = 0;
    const offPing = client.onPing((p) => {
      const id = ++pingId;
      setPings((list) => [...list, { id, ...p }]);
      setTimeout(() => setPings((list) => list.filter((x) => x.id !== id)), 2200);
    });
    // 开发模式下 effect 会先挂载再卸载一次，被卸载掉的那次连接报的错不用管。
    let alive = true;
    client.start().catch((e) => alive && setFailure(e instanceof Error ? e.message : String(e)));
    return () => {
      alive = false;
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
  if (!view || !pkg) return <div className="center-note muted">连接中…</div>;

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
      <StoryLayer view={view} pkg={pkg} actions={actions} />
    </>
  );
}
