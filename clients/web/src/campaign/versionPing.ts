/**
 * 桌面收到新的战役存档版本（#293：秘密议程扣影响力、公开或移出持有牌）时，告诉同一浏览器里开着的战役页马上重读，
 * 不用等下一轮轮询。战役页不连桌面的实时连接，所以借浏览器的标签页广播；别的设备上照旧靠轮询跟上。
 */
const CHANNEL = "tactable.campaign-version";
type Ping = { campaignId: string; version: number };

export function announceCampaignVersion(campaignId: string, version: number) {
  const channel = new BroadcastChannel(CHANNEL);
  channel.postMessage({ campaignId, version } satisfies Ping);
  channel.close();
}

/** 返回取消订阅的函数，给 useEffect 收尾用。 */
export function onCampaignVersion(listener: (ping: Ping) => void) {
  const channel = new BroadcastChannel(CHANNEL);
  channel.onmessage = (e: MessageEvent<Ping>) => listener(e.data);
  return () => channel.close();
}
