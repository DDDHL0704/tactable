/** 后端收的 ZIP 上限（契约第 4 节）。 */
export const MAX_ZIP = 24 * 1024 * 1024;

/** 看一眼的结果：zip 为 false 是文件尾找不到 ZIP 目录，肯定不是 ZIP；id 读不出时为空，交给后端判断。 */
export type Peek = { zip: boolean; id?: string; name?: string; nameZh?: string };

/**
 * 导入前先看一眼 ZIP 里的内容包是哪个：只读压缩包目录，找到根目录的 package.json 解出来取编号和名字，不解整包。
 * 用途是导入前问一句“会替换已有的某某”（后端按编号整体替换，不问会把编辑器里存过的改动冲掉）；
 * 不是 ZIP 的文件直接说清楚，后端对这种文件只回框架的英文原话。
 * 别的读不出来（ZIP64、没有 package.json、JSON 坏了）就不带编号，照常上传，由后端给出真正的错误。
 */
export async function peekPackage(file: File): Promise<Peek> {
  try {
    const buf = new Uint8Array(await file.arrayBuffer());
    const dv = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
    // 目录尾记录在文件最后，后面最多跟 65535 字节的注释。
    let end = -1;
    for (let p = buf.length - 22; p >= Math.max(0, buf.length - 22 - 65535); p--) {
      if (dv.getUint32(p, true) === 0x06054b50) {
        end = p;
        break;
      }
    }
    if (end < 0) return { zip: false };
    const count = dv.getUint16(end + 10, true);
    let p = dv.getUint32(end + 16, true);
    const utf8 = new TextDecoder();
    for (let i = 0; i < count && dv.getUint32(p, true) === 0x02014b50; i++) {
      const method = dv.getUint16(p + 10, true);
      const size = dv.getUint32(p + 20, true);
      const nameLen = dv.getUint16(p + 28, true);
      const skip = nameLen + dv.getUint16(p + 30, true) + dv.getUint16(p + 32, true);
      const local = dv.getUint32(p + 42, true);
      if (utf8.decode(buf.subarray(p + 46, p + 46 + nameLen)) === "package.json") {
        const start = local + 30 + dv.getUint16(local + 26, true) + dv.getUint16(local + 28, true);
        const raw = buf.subarray(start, start + size);
        const bytes = method === 0 ? raw : method === 8 ? new Uint8Array(await new Response(new Blob([raw]).stream().pipeThrough(new DecompressionStream("deflate-raw"))).arrayBuffer()) : null;
        if (!bytes) return { zip: true };
        const pkg = JSON.parse(utf8.decode(bytes)) as { id?: unknown; name?: unknown; nameZh?: unknown };
        const text = (v: unknown) => (typeof v === "string" ? v : undefined);
        return { zip: true, id: text(pkg.id), name: text(pkg.name), nameZh: text(pkg.nameZh) };
      }
      p += 46 + skip;
    }
    return { zip: true };
  } catch {
    return { zip: true };
  }
}
