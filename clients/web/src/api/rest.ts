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
  rooms: () => request<RoomSummary[]>("/api/rooms"),
  createRoom: (body: { name: string; mode: Mode; packageId: string; scenarioId: string }) =>
    request<{ roomId: string; code: string }>("/api/rooms", json(body)),
  archiveRoom: (roomId: string) =>
    fetch(`/api/rooms/${encodeURIComponent(roomId)}/archive`, { method: "POST" }).then(() => undefined),
};

export const assetUrl = (assetId: string) => `/api/assets/${encodeURIComponent(assetId)}`;
