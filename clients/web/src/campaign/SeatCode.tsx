import { useEffect, useState } from "react";
import { api, ApiError } from "../api/rest";
import type { RecoveredSeat } from "../api/types";
import { CopyButton } from "../ui/CopyButton";
import { codeFailure, codeNoted, codeReady, noteCode } from "./recovery";

/**
 * 本席的恢复码，一直摆在战役页顶栏。第一次看到时占一整行，说一句拿它做什么，复制或记好了就收回顶栏。
 * 码只留在页面里，不写进网址和本机存储。
 */
export function SeatCode({ campaignId }: { campaignId: string }) {
  const [code, setCode] = useState<string | null>(null);
  const [noted, setNoted] = useState(() => codeNoted(campaignId));
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  useEffect(() => {
    let live = true;
    let timer = 0;
    const read = () =>
      api.recoveryCode(campaignId).then(
        (r) => live && setCode(r.code),
        (e) => {
          // 断网读不到就过几秒再读；服务器说没有（没入席、旧服务器）就不摆。
          if (live && !(e instanceof ApiError && e.status < 500)) timer = window.setTimeout(read, 5000);
        },
      );
    void read();
    return () => {
      live = false;
      clearTimeout(timer);
    };
  }, [campaignId]);

  const note = (v: boolean) => {
    noteCode(campaignId, v);
    setNoted(v);
  };
  const rotate = async () => {
    setBusy(true);
    setFailure(null);
    try {
      setCode((await api.rotateRecoveryCode(campaignId)).code);
      setAsking(false);
      // 手上记的那串作废了，新的要重新记。
      note(false);
    } catch (e) {
      setFailure(codeFailure(e));
    } finally {
      setBusy(false);
    }
  };

  if (!code) return null;
  return (
    <div className={noted ? "seat-code" : "seat-code fresh"}>
      <span>恢复码</span>
      <b>{code}</b>
      {asking ? (
        <>
          <span className="code-says">{failure ?? "换一串后，旧的马上作废"}</span>
          <button className="primary" disabled={busy} onClick={() => void rotate()}>
            换掉
          </button>
          <button disabled={busy} onClick={() => setAsking(false)}>
            算了
          </button>
        </>
      ) : (
        <>
          {!noted && <span className="code-says">记下来。换浏览器、换地址、清了数据，输这串就能坐回来</span>}
          <CopyButton text={code} label="复制" ask="复制这串恢复码" onCopied={() => note(true)} />
          {noted ? <button onClick={() => setAsking(true)}>换一串</button> : <button onClick={() => note(true)}>记好了</button>}
        </>
      )}
    </div>
  );
}

/** 输恢复码坐回席位。给了 campaignId 就只认这个战役的码，大厅里不给。 */
export function CodeEntry({ campaignId, action, onSeated }: { campaignId?: string; action: string; onSeated: (r: RecoveredSeat) => void }) {
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const submit = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const r = await api.recoverSeat(text, campaignId);
      // 输得出来就是记着的，不用再提醒。
      noteCode(r.campaignId);
      onSeated(r);
    } catch (e) {
      setFailure(codeFailure(e));
      setBusy(false);
    }
  };
  const ready = codeReady(text);
  return (
    <form
      className="code-entry"
      onSubmit={(e) => {
        e.preventDefault();
        if (ready && !busy) void submit();
      }}
    >
      <input placeholder="恢复码" aria-label="恢复码" value={text} maxLength={16} autoComplete="off" autoCapitalize="characters" autoCorrect="off" spellCheck={false} onChange={(e) => setText(e.target.value)} />
      <button className={ready ? "primary" : undefined} disabled={!ready || busy}>
        {action}
      </button>
      {failure && (
        <p className="error" role="alert">
          {failure}
        </p>
      )}
    </form>
  );
}

/** 本席用恢复码在别的设备上打开了：这里什么都不留，可以再输码换回来。 */
export function SeatMoved({ campaignId, onSeated }: { campaignId: string; onSeated: (r: RecoveredSeat) => void }) {
  return (
    <div className="seat-moved">
      <h2 role="alert">席位已在另一台设备上打开</h2>
      <CodeEntry campaignId={campaignId} action="换回这台设备" onSeated={onSeated} />
      <a href="#/">回大厅</a>
    </div>
  );
}
