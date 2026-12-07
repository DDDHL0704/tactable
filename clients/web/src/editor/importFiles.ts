// 批量导入：从拖进来的文件、文件夹或文件选择框里收集图片，按文件名自然排序后逐个上传。

const IMAGE = /\.(png|jpe?g|gif|webp)$/i;

/** 拖进来的可能是文件夹，用 webkitGetAsEntry 递归展开。 */
export async function filesFromDrop(dt: DataTransfer): Promise<File[]> {
  const entries = Array.from(dt.items)
    .map((item) => item.webkitGetAsEntry?.())
    .filter((e): e is FileSystemEntry => Boolean(e));
  // 浏览器不支持条目接口时退回到平铺的文件列表。
  if (entries.length === 0) return sortImages(Array.from(dt.files));
  const out: File[] = [];
  for (const entry of entries) await walk(entry, out);
  return sortImages(out);
}

export const filesFromInput = (list: FileList | null) => sortImages(Array.from(list ?? []));

async function walk(entry: FileSystemEntry, out: File[]) {
  if (entry.isFile) {
    out.push(await new Promise<File>((resolve, reject) => (entry as FileSystemFileEntry).file(resolve, reject)));
    return;
  }
  const reader = (entry as FileSystemDirectoryEntry).createReader();
  // readEntries 每次只返回一批，要读到空为止。
  for (;;) {
    const batch = await new Promise<FileSystemEntry[]>((resolve, reject) => reader.readEntries(resolve, reject));
    if (batch.length === 0) break;
    for (const child of batch) await walk(child, out);
  }
}

const collator = new Intl.Collator("zh-CN", { numeric: true, sensitivity: "base" });

function sortImages(files: File[]) {
  return files.filter((f) => IMAGE.test(f.name)).sort((a, b) => collator.compare(a.name, b.name));
}

/** 文件名去掉扩展名就是默认名称。 */
export const baseName = (file: File) => file.name.replace(/\.[^.]+$/, "").trim() || "未命名";

/** 生成短编号：前缀加时间和随机数，同一批里不会撞。 */
let counter = 0;
export const newId = (prefix: string) =>
  `${prefix}-${Date.now().toString(36)}${(counter++ % 1296).toString(36).padStart(2, "0")}${Math.random().toString(36).slice(2, 5)}`;

/** 读图片的像素尺寸，板块导入时用来猜它占几格。 */
export function imageSize(file: File): Promise<{ w: number; h: number } | null> {
  return new Promise((resolve) => {
    const url = URL.createObjectURL(file);
    const img = new Image();
    img.onload = () => {
      resolve({ w: img.naturalWidth, h: img.naturalHeight });
      URL.revokeObjectURL(url);
    };
    img.onerror = () => {
      resolve(null);
      URL.revokeObjectURL(url);
    };
    img.src = url;
  });
}
