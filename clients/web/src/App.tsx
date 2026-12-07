import { useEffect, useState } from "react";
import { FixtureTable } from "./table/FixtureTable";
import { LiveTable } from "./table/LiveTable";
import { Lobby } from "./ui/Lobby";

// 路由只有三种，用 hash 就够：#/ 大厅，#/room/<id> 对局，#/fixture 本地样例。
type Route = { page: "lobby" } | { page: "room"; roomId: string } | { page: "fixture" };

function parse(hash: string): Route {
  const room = /^#\/room\/([^/]+)$/.exec(hash);
  if (room) return { page: "room", roomId: decodeURIComponent(room[1]) };
  if (hash === "#/fixture") return { page: "fixture" };
  return { page: "lobby" };
}

export function App() {
  const [route, setRoute] = useState(() => parse(location.hash));
  useEffect(() => {
    const onHash = () => setRoute(parse(location.hash));
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);

  if (route.page === "fixture") return <FixtureTable />;
  if (route.page === "room") return <LiveTable key={route.roomId} roomId={route.roomId} />;
  return <Lobby onEnter={(id) => (location.hash = `#/room/${encodeURIComponent(id)}`)} />;
}
