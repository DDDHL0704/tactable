import { useEffect, useState } from "react";
import { CampaignPage } from "./campaign/CampaignPage";
import { StoryGallery } from "./campaign/StoryGallery";
import { Editor } from "./editor/Editor";
import { FixtureTable } from "./table/FixtureTable";
import { LiveTable } from "./table/LiveTable";
import { mayLeave } from "./ui/leaveGuard";
import { Lobby } from "./ui/Lobby";

// 路由用 hash 就够：#/ 大厅，#/room/<id> 对局，#/content/<id> 编辑内容包，#/campaign/<id> 战役存档，#/fixture 本地样例（#/fixture/p2 从英雄方看，#/fixture/campaign 战役版，#/fixture/inserted 插入行动，#/fixture/attack 攻击确认，#/fixture/check/p2 检定，#/fixture/foe 看对方连走几步（/hits 看头上冒的字，/hurt 看掉血的来路、改地形和换目标，/story 看触发剧情），#/fixture/mission 有剧本的任务，再加 /walk 看移动、/land 看大型棋子落位），#/fixture/story 战役剧本样例。
// #/room/<id>/review/<存档id> 是从战役任务记录回看已结算的房间（#664），进不了房就回那个存档的任务记录。
// #/campaign/<id>/join 是入席邀请：打开的人点“加入战役”就绑定存档里空着的座位（第一关前就要对方入席时用）。
// 邀请链接后面带 ?pkg=&book=&seat=，没入席读不到存档时靠它画出是哪本书、以哪一方加入。
type Route =
  | { page: "lobby" }
  | { page: "room"; roomId: string; reviewOf?: string }
  | { page: "content"; packageId: string }
  | { page: "campaign"; campaignId: string; invite: boolean }
  | { page: "fixture" }
  | { page: "story-fixture" };

function parse(hash: string): Route {
  const room = /^#\/room\/([^/]+)(?:\/review\/([^/]+))?$/.exec(hash);
  if (room) return { page: "room", roomId: decodeURIComponent(room[1]), ...(room[2] ? { reviewOf: decodeURIComponent(room[2]) } : {}) };
  const content = /^#\/content\/([^/]+)$/.exec(hash);
  if (content) return { page: "content", packageId: decodeURIComponent(content[1]) };
  const campaign = /^#\/campaign\/([^/?]+)(\/join)?(?:\?.*)?$/.exec(hash);
  if (campaign) return { page: "campaign", campaignId: decodeURIComponent(campaign[1]), invite: Boolean(campaign[2]) };
  if (/^#\/fixture(\/campaign|\/inserted|\/foe(\/hits|\/hurt|\/story|\/round|\/score)?|\/mission|\/attack(\/dice|\/confirm|\/old|\/watch|\/wound|\/push)?|\/check(\/old|\/watch)?)?(\/walk|\/land|\/groups|\/deploy|\/strain(\/stuck)?|\/undo|\/steps(\/ask)?|\/crate(\/keep)?|\/swap|\/cards|\/arms(\/used)?|\/big(\/turn)?|\/gift|\/dash|\/strike|\/why(\/slow)?|\/goal\/(far|near|win)|\/costs\/[1-6]|\/crowd\/[4-7])?(\/p[12])?$/.test(hash)) return { page: "fixture" };
  if (hash.startsWith("#/fixture/story")) return { page: "story-fixture" };
  return { page: "lobby" };
}

export function App() {
  const [route, setRoute] = useState(() => parse(location.hash));
  useEffect(() => {
    // 记着当前页的网址：离开被拒时把地址栏换回去，页面和草稿原样留着。
    // 用 replaceState 换回，不会再触发 hashchange；代价是浏览历史里刚退到的那一条变成当前页。
    let here = location.href;
    const onHash = () => {
      if (!mayLeave()) {
        history.replaceState(history.state, "", here);
        return;
      }
      here = location.href;
      setRoute(parse(location.hash));
    };
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);

  if (route.page === "fixture") return <FixtureTable />;
  if (route.page === "story-fixture") return <StoryGallery />;
  if (route.page === "content") return <Editor key={route.packageId} packageId={route.packageId} />;
  if (route.page === "campaign") return <CampaignPage key={route.campaignId} campaignId={route.campaignId} invite={route.invite} />;
  if (route.page === "room") return <LiveTable key={route.roomId} roomId={route.roomId} reviewOf={route.reviewOf} />;
  return <Lobby onEnter={(id) => (location.hash = `#/room/${encodeURIComponent(id)}`)} />;
}
