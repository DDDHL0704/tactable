import { useState } from "react";

/** 复制一段字。局域网的 http 地址没有 navigator.clipboard，退回老办法，再不行就弹出来让人自己复制。 */
async function copyText(text: string, ask: string) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    const box = document.createElement("textarea");
    box.value = text;
    document.body.append(box);
    box.select();
    const ok = document.execCommand("copy");
    box.remove();
    if (!ok) prompt(ask, text);
    return ok;
  }
}

/** ask 是复制不了时弹出来的那句话。 */
export function CopyButton({ text, label, ask, className, onCopied }: { text: string; label: string; ask: string; className?: string; onCopied?: () => void }) {
  const [done, setDone] = useState(false);
  const copy = async () => {
    if (!(await copyText(text, ask))) return;
    onCopied?.();
    setDone(true);
    setTimeout(() => setDone(false), 2000);
  };
  return (
    <button type="button" className={className} onClick={() => void copy()}>
      {done ? "已复制" : label}
    </button>
  );
}
