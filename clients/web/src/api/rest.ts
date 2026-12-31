import { getIdentity } from "../identity";
import type { Campaign, CampaignSides, CampaignSummary, ContentPackage, Mode, NewCampaign, PackageSummary, Plan, RecoveredSeat, RoomSummary, Seat } from "./types";
import type { MissionLoadout } from "../campaign/story";
import type { ActiveChoice } from "../campaign/activeChoices";

/** 后端的错误：message 是给人看的那句话，另外留着状态码和响应体（存档版本冲突时里面带最新存档）。 */
export class ApiError extends Error {
  status: number;
  body: { error?: string; code?: string; campaign?: Campaign } | null;
  /** 服务器让等多少秒再试，没说就是 0。 */
  retryAfter: number;
  constructor(message: string, status: number, body: ApiError["body"], retryAfter = 0) {
    super(message);
    this.status = status;
    this.body = body;
    this.retryAfter = retryAfter;
  }
}

/** 存档版本冲突时后端给的最新存档；别的错误返回 null。 */
export const conflictCampaign = (e: unknown): Campaign | null =>
  e instanceof ApiError && e.status === 409 && e.body?.code === "campaign_version_conflict" ? (e.body.campaign ?? null) : null;

/** 发请求，出错时抛 ApiError；成功返回原始响应，要读响应头的接口自己取。 */
async function send(path: string, init?: RequestInit): Promise<Response> {
  const res = await fetch(path, init);
  if (!res.ok) {
    // 后端的业务错误是 {error: "中文短句"}，取出来直接给人看。
    const text = await res.text().catch(() => "");
    let body: ApiError["body"] = null;
    try {
      body = JSON.parse(text) as ApiError["body"];
    } catch {
      // 不是 JSON 就原样显示
    }
    throw new ApiError(body?.error ?? (text || `${res.status} ${res.statusText}`), res.status, body, Number(res.headers.get("Retry-After")) || 0);
  }
  return res;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await send(path, init);
  return res.status === 204 ? (undefined as T) : ((await res.json()) as T);
}

/** 内容包的修订号（#662）：读包和保存成功时后端在这个响应头里给，编辑器存盘时原样带回去当基线。 */
const REVISION = "X-Package-Revision";

const json = (body: unknown, method = "POST"): RequestInit => ({
  method,
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(body),
});
/** 开局方案、故事书战役只给本人读写，用浏览器本地的 playerId 认人。 */
const player = (init: RequestInit = {}): RequestInit => ({ ...init, headers: { ...init.headers, "X-Player-Id": getIdentity().playerId } });

const packageReads = new Map<string, Promise<ContentPackage>>();

export const api = {
  packages: () => request<PackageSummary[]>("/api/packages"),
  /** 大厅几处会同时要同一个内容包（几兆）：正在读的那一次共用，读完就放掉，下次照旧问服务器。 */
  package: (id: string) => {
    const running = packageReads.get(id);
    if (running) return running;
    const read = request<ContentPackage>(`/api/packages/${encodeURIComponent(id)}`).finally(() => packageReads.delete(id));
    packageReads.set(id, read);
    return read;
  },
  /** 编辑器读包：连同修订号一起拿（#662），旧服务器没有这个头时 revision 为 null。 */
  packageForEdit: async (id: string) => {
    const res = await send(`/api/packages/${encodeURIComponent(id)}`);
    return { pkg: (await res.json()) as ContentPackage, revision: res.headers.get(REVISION) };
  },
  /**
   * 整包写入，同 id 的内容包会被整体替换。带上读包时的 revision，包在别处被改过就 409 不写（#662）；
   * 不带就直接替换（大厅新建、导入用）。成功时返回新的修订号。
   */
  savePackage: async (pkg: ContentPackage, revision?: string | null) => {
    const res = await send(`/api/packages/${encodeURIComponent(pkg.id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json", ...(revision ? { [REVISION]: revision } : {}) },
      body: JSON.stringify(pkg),
    });
    return { revision: res.headers.get(REVISION) };
  },
  /** 上传一张图片到内容包，返回资源编号。后端每次只收一个文件。 */
  uploadAsset: (packageId: string, file: File) => {
    const form = new FormData();
    form.append("file", file);
    return request<{ assetId: string; url: string }>(`/api/packages/${encodeURIComponent(packageId)}/assets`, {
      method: "POST",
      body: form,
    });
  },
  /** 整包导入 ZIP（根目录 package.json 加 assets/），同编号的内容包整体替换，返回包编号。 */
  importPackage: (file: File) => {
    const form = new FormData();
    form.append("file", file);
    return request<{ id: string }>("/api/packages/import", { method: "POST", body: form });
  },
  rooms: () => request<RoomSummary[]>("/api/rooms"),
  /** 故事书战役开房要认人：后端按存档绑定的座位检查谁能选关。freeSetup 是遭遇战的自由桌面，不走标准开场。 */
  createRoom: (body: { name: string; mode: Mode; packageId: string; scenarioId: string; campaignId?: string; missionId?: string; version?: number; freeSetup?: boolean }) =>
    request<{ roomId: string; code: string }>("/api/rooms", player(json(body))),
  /** 房间开局时的内容包快照（#667）：开局后包被改过（费用、卡牌），桌面上仍按开局那一份显示。归档或不存在的房间 404。 */
  roomPackage: (roomId: string) => request<ContentPackage>(`/api/rooms/${encodeURIComponent(roomId)}/package`),
  archiveRoom: (roomId: string) => request<void>(`/api/rooms/${encodeURIComponent(roomId)}/archive`, player({ method: "POST" })),

  // 故事书战役只对绑定了座位的两个人可见，所以存档接口一律带 playerId。
  // 写存档的接口带上读到的 version（后端还没有版本时是 undefined，JSON 里就不出现）；被别人先改了返回 409。
  campaigns: () => request<CampaignSummary[]>("/api/campaigns", player()),
  campaign: (id: string) => request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}`, player()),
  /** 按书走的战役用建档时那份内容包（#1254）：安装的包后来换了版本、撤了书，旧存档照旧能打。自由战役没有这一份，404。 */
  campaignPackage: (id: string) => request<ContentPackage>(`/api/campaigns/${encodeURIComponent(id)}/package`, player()),
  /** 故事书任务里正在等本人选择的存档和房间（#672），见 campaign/activeChoices.ts。 */
  activeChoices: () => request<ActiveChoice[]>("/api/campaigns/active-choices", player()),
  createCampaign: (body: NewCampaign) => request<Campaign>("/api/campaigns", player(json(body))),
  saveCampaign: (id: string, body: { name: string; sides: CampaignSides; version?: number }) => request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}`, player(json(body, "PUT"))),
  deleteCampaign: (id: string, version?: number) =>
    request<void>(`/api/campaigns/${encodeURIComponent(id)}`, player({ method: "DELETE", headers: version === undefined ? {} : { "If-Match": `"${version}"` } })),
  /** 选关前登记翻开的支线候选，下一步只在这几个里选。 */
  sideChoices: (id: string, missionIds: string[], version?: number) =>
    request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/story/side-choices`, player(json({ missionIds, version }, "PUT"))),
  /** 回答战役流程的分支待选（E2）：任务选项直接开房返回 {roomId, code}，关末选关和跳过返回更新后的存档。 */
  storyChoice: (id: string, version: number | undefined, choiceId: string, optionId: string) =>
    request<{ roomId: string; code: string } | Campaign>(`/api/campaigns/${encodeURIComponent(id)}/story/choice`, player(json({ version, choiceId, optionId }))),
  skipStep: (id: string, stepId: string, version?: number) =>
    request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/story/skip`, player(json({ stepId, version }))),
  /** 整备接口（契约第 12 节）：都带 version，成功返回按本人座位投影的存档。 */
  /** 关前整理物品（#245）：整份替换已存的方案，空方案就是清除；超上限返回 409，error 是服务器写好的原因。 */
  loadout: (id: string, body: MissionLoadout & { version?: number }) =>
    request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/preparation/loadout`, player(json(body, "PUT"))),
  /**
   * 英雄方关前整理有没保存的改动（#677）：editing 为 true 时服务器保留 30 秒，期间指挥官方开房被拒；false 清掉。
   * 不改存档版本，成功返回 204。
   */
  loadoutEditing: (id: string, body: { version: number; editing: boolean }) =>
    request<void>(`/api/campaigns/${encodeURIComponent(id)}/preparation/loadout-editing`, player(json(body, "PUT"))),
  prepare: (id: string, action: PrepAction, body: { version?: number } & Record<string, unknown>) =>
    request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/preparation/${action}`, player(json(body))),
  /** 恢复码：本席自己看、换一串；在别处输入就坐回这一席。码只走这三个接口的正文。 */
  recoveryCode: (id: string) => request<{ seat: Seat; code: string }>(`/api/campaigns/${encodeURIComponent(id)}/recovery-code`, player()),
  rotateRecoveryCode: (id: string) => request<{ seat: Seat; code: string }>(`/api/campaigns/${encodeURIComponent(id)}/recovery-code/rotate`, player({ method: "POST" })),
  recoverSeat: (code: string, campaignId?: string) => request<RecoveredSeat>("/api/campaigns/recover", player(json({ code, campaignId }))),
  /** 要手选支线的书：英雄方打开邀请链接后先入席（第一关前没有房间可入座），再挑支线。 */
  /** 凭入席邀请绑定存档里空着的座位（第 12 节）；已绑定的人重试取回本席存档。 */
  joinCampaign: (id: string) => request<Campaign>(`/api/campaigns/${encodeURIComponent(id)}/join`, player({ method: "POST" })),

  plans: (packageId: string) => request<Plan[]>(`/api/plans?packageId=${encodeURIComponent(packageId)}`, player()),
  savePlan: (plan: Plan) => {
    const { id, ...body } = plan;
    return request<Plan>(`/api/plans/${encodeURIComponent(id)}`, player(json(body, "PUT")));
  },
  deletePlan: (id: string) => request<void>(`/api/plans/${encodeURIComponent(id)}`, player({ method: "DELETE" })),
};

export type PrepAction = "setup" | "buy" | "sell" | "undo" | "finish-class" | "finish" | "adjust" | "resolve-agenda" | "side-deck";

export const assetUrl = (assetId: string) => `/api/assets/${encodeURIComponent(assetId)}`;
