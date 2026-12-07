import type { ContentPackage, Mode, PackageSummary, RoomSummary } from "./types";

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, init);
  if (!res.ok) {
    const text = await res.text().catch(() => "");
    throw new Error(text || `${res.status} ${res.statusText}`);
  }
  return (await res.json()) as T;
}

const json = (body: unknown): RequestInit => ({
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(body),
});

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
  createRoom: (body: { name: string; mode: Mode; packageId: string; scenarioId: string }) =>
    request<{ roomId: string; code: string }>("/api/rooms", json(body)),
  archiveRoom: (roomId: string) =>
    fetch(`/api/rooms/${encodeURIComponent(roomId)}/archive`, { method: "POST" }).then(() => undefined),
};

export const assetUrl = (assetId: string) => `/api/assets/${encodeURIComponent(assetId)}`;
