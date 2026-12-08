import { getIdentity } from "../identity";
import type { Campaign, CampaignSides, CampaignSummary, ContentPackage, Mode, NewCampaign, PackageSummary, Plan, RoomSummary } from "./types";

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, init);
  if (!res.ok) {
    // 后端的业务错误是 {error: "中文短句"}，取出来直接给人看。
    const text = await res.text().catch(() => "");
    let message = text;
    try {
      message = (JSON.parse(text) as { error?: string }).error ?? text;
    } catch {
      // 不是 JSON 就原样显示
    }
    throw new Error(message || `${res.status} ${res.statusText}`);
  }
  return res.status === 204 ? (undefined as T) : ((await res.json()) as T);
}

const json = (body: unknown, method = "POST"): RequestInit => ({
  method,
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(body),
});
/** 开局方案、故事书战役只给本人读写，用浏览器本地的 playerId 认人。 */
const player = (init: RequestInit = {}): RequestInit => ({ ...init, headers: { ...init.headers, "X-Player-Id": getIdentity().playerId } });

export const api = {
  packages: () => request<PackageSummary[]>("/api/packages"),
  package: (id: string) => request<ContentPackage>(`/api/packages/${encodeURIComponent(id)}`),
  /** 整包写入，同 id 的内容包会被整体替换。 */
  savePackage: (pkg: ContentPackage) =>
    request<{ id: string }>(`/api/packages/${encodeURIComponent(pkg.id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(pkg),
    }),
  /** 上传一张图片到内容包，返回资源编号。后端每次只收一个文件。 */
  uploadAsset: (packageId: string, file: File) => {
    const form = new FormData();
    form.append("file", file);
    return request<{ assetId: string; url: string }>(`/api/packages/${encodeURIComponent(packageId)}/assets`, {
      method: "POST",
      body: form,
    });
  },
  rooms: () => request<RoomSummary[]>("/api/rooms"),
  /** 故事书战役开房要认人：后端按存档绑定的座位检查谁能选关。 */
  createRoom: (body: { name: string; mode: Mode; packageId: string; scenarioId: string; campaignId?: string; missionId?: string }) =>
    request<{ roomId: string; code: string }>("/api/rooms", player(json(body))),
  archiveRoom: (roomId: string) => request<void>(`/api/rooms/${encodeURIComponent(roomId)}/archive`, player({ method: "POST" })),

  // 故事书战役只对绑定了座位的两个人可见，所以存档接口一律带 playerId。
  campaigns: () => request<CampaignSummary[]>("/api/campaigns", player()),
  campaign: (id: string) => request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}`, player()),
  createCampaign: (body: NewCampaign) => request<Campaign>("/api/campaigns", player(json(body))),
  saveCampaign: (id: string, body: { name: string; sides: CampaignSides }) => request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}`, player(json(body, "PUT"))),
  deleteCampaign: (id: string) => request<void>(`/api/campaigns/${encodeURIComponent(id)}`, player({ method: "DELETE" })),
  /** 选关前登记翻开的支线候选，下一步只在这几个里选。 */
  sideChoices: (id: string, missionIds: string[]) =>
    request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/story/side-choices`, player(json({ missionIds }, "PUT"))),
  skipStep: (id: string, stepId: string) => request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/story/skip`, player(json({ stepId }))),

  plans: (packageId: string) => request<Plan[]>(`/api/plans?packageId=${encodeURIComponent(packageId)}`, player()),
  savePlan: (plan: Plan) => {
    const { id, ...body } = plan;
    return request<Plan>(`/api/plans/${encodeURIComponent(id)}`, player(json(body, "PUT")));
  },
  deletePlan: (id: string) => request<void>(`/api/plans/${encodeURIComponent(id)}`, player({ method: "DELETE" })),
};

export const assetUrl = (assetId: string) => `/api/assets/${encodeURIComponent(assetId)}`;
