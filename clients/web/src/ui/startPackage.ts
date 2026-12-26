import type { ContentPackage } from "../api/types";

/** 列表里第一个带故事书的内容包，都没有就是第一个。列表接口不带故事书，得逐个读整包；读不到的跳过。 */
export async function firstWithBooks(ids: string[], read: (id: string) => Promise<Pick<ContentPackage, "storybooks">>): Promise<string> {
  // 只有一个就不用挑。
  if (ids.length > 1) {
    for (const id of ids) {
      const pkg = await read(id).catch(() => null);
      if (pkg?.storybooks?.length) return id;
    }
  }
  return ids[0];
}
