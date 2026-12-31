import { ApiError } from "../api/rest";
import type { RecoveredSeat } from "../api/types";

/** 恢复码 8 个字，横线、空格不算。凑够了才让交，免得白用掉一次机会（一分钟错五次要等五分钟）。 */
export const codeReady = (text: string) => text.replace(/[\s-]/g, "").length === 8;

/** 坐回来以后去哪：任务开着就进房接着打，没有就到战役页。 */
export const seatHash = (r: RecoveredSeat) => (r.activeRoomId ? `#/room/${encodeURIComponent(r.activeRoomId)}` : `#/campaign/${encodeURIComponent(r.campaignId)}`);

/** 去那一页。本来就在那一页时网址不变，页面不会自己重开，返回 false 让那一页重读。 */
export function goSeat(r: RecoveredSeat) {
  const to = seatHash(r);
  if (location.hash === to) return false;
  location.hash = to;
  return true;
}

/** 坐不回去时说什么。服务器不说是码错、换过还是坐着对面，这里把三种都列出来让人自己对。 */
export function codeFailure(e: unknown): string {
  if (!(e instanceof ApiError)) return "没连上服务器，再试一次";
  if (e.body?.code === "recovery_limited") return `试得太多了，${e.retryAfter ? `${Math.ceil(e.retryAfter / 60)} 分钟后` : "过几分钟"}再试`;
  if (e.body?.code === "recovery_failed") return "坐不回去：码不对、已经换过，或者这个浏览器坐着对面那一席";
  return e.status >= 500 ? "没连上服务器，再试一次" : e.message;
}

// 记没记过这一串，只记“记过了”，码本身不存在本机。
const notedKey = (campaignId: string) => `tactable.code-noted:${campaignId}`;
export const codeNoted = (campaignId: string) => localStorage.getItem(notedKey(campaignId)) !== null;
export function noteCode(campaignId: string, noted = true) {
  if (noted) localStorage.setItem(notedKey(campaignId), "1");
  else localStorage.removeItem(notedKey(campaignId));
}
