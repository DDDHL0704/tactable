/**
 * 新编号（UUID v4，后端按 Guid 读）。crypto.randomUUID 只在 https 和本机地址下才有，从局域网的 http 地址打开就没有，
 * 所以要编号都从这里拿，不直接调它。
 */
export function newId(): string {
  if (crypto.randomUUID) return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  // v4 的固定位：第 13 位十六进制是 4，第 17 位是 8～b。
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join("-");
}
