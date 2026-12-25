import * as signalR from "@microsoft/signalr";
import { once } from "./once";
import type { Measure, MeasureTarget, Op, ReachCell, Result, Seat, TableView } from "./types";

/** offline 只在进房被服务器拒绝（房间没了、身份无效）时出现，原因在 failure 里；网络问题一直重试。 */
export type ConnectionState = "connecting" | "online" | "reconnecting" | "offline";

// 两个人隔着外网玩，断线后要能自己接上：一直重试，间隔逐步拉长到 5 秒。
const RETRY = [0, 1000, 3000];
const retryDelay = (n: number) => RETRY[n] ?? 5000;
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
// 心跳和服务端配对（#84）：服务端每 5 秒发心跳（KeepAliveInterval），客户端 12 秒收不到任何消息就算断线，
// 至少留两次心跳的余量，网络悄悄断掉（系统没报离线）时十几秒内发现。
// 客户端每 5 秒给服务端发心跳，服务端 ClientTimeoutInterval 是 15 秒。
// 两边改任何一个都要同时看另一边：超时短于对方心跳的两倍，空闲连接会被误判断线。
const SERVER_TIMEOUT = 12_000;
const KEEP_ALIVE = 5_000;
const { Connected, Reconnecting } = signalR.HubConnectionState;

/** 服务器抛的 HubException 带一长串英文前缀，只留后面的中文原因。 */
function reason(e: unknown) {
  const text = e instanceof Error ? e.message : String(e);
  return text.replace(/^.*HubException:\s*/s, "");
}

/** 发出后断线、不知道服务器做没做的操作。base 是发出时已知的最大序号。 */
type Unsure = { op: Op; base: number; resolve: (r: Result) => void; reject: (e: unknown) => void };

/**
 * 一个房间的 SignalR 连接。服务器每次状态变化都推一份完整的 TableView，
 * 前端只负责显示和发操作，不在本地推算状态。
 *
 * 断线后用同一玩家 ID 重新进房，拿到最新桌面、核对完断线时没回音的操作，才回到 online 开放操作。
 */
export class TableClient {
  private conn: signalR.HubConnection;
  private viewListeners = new Set<(v: TableView) => void>();
  private pingListeners = new Set<(p: { seat: Seat | null; x: number; y: number }) => void>();
  private stateListeners = new Set<(s: ConnectionState) => void>();
  state: ConnectionState = "connecting";
  /** 进房被拒的原因。 */
  failure: string | null = null;
  /** 在房里时房间被归档了（#668）：桌面停在归档那一刻，不再重连。 */
  archived = false;
  private last: TableView | null = null;
  /** 自己已确认生效的操作里最大的序号；推送可能还没到，所以单独记。 */
  private acked = -1;
  private unsure: Unsure[] = [];
  private stopped = false;

  constructor(
    private readonly roomId: string,
    private readonly playerId: string,
    private readonly nickname: string,
  ) {
    this.conn = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/table")
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (c) => retryDelay(c.previousRetryCount) })
      .withServerTimeout(SERVER_TIMEOUT)
      .withKeepAliveInterval(KEEP_ALIVE)
      .build();
    this.conn.on("View", (v: TableView) => this.show(v));
    this.conn.on("Pinged", (p: { seat: Seat | null; x: number; y: number }) => this.pingListeners.forEach((f) => f(p)));
    // 房间被归档（#668，比如另一方在战役页放弃了任务）：服务器通知还连着的人。只认本房间的；
    // 它排在之前的推送后面，收到时桌面已经是最后一份，直接停在这里。
    this.conn.on("RoomArchived", (n: { roomId: string }) => {
      if (n.roomId !== this.roomId || this.stopped) return;
      console.info(`[tactable] 房间 ${this.roomId} 已归档，停止操作`);
      this.archived = true;
      this.end("房间已归档");
    });
    this.conn.onreconnecting(() => this.setState("reconnecting"));
    // 重连后连接 id 变了，要重新 JoinRoom，服务器按 playerId 恢复座位并给最新桌面。
    this.conn.onreconnected(() => void this.enter());
    // 服务器不让自动重连的断开（比如推送积压被踢的慢连接）走到这里：从头再连。
    this.conn.onclose(() => {
      if (!this.stopped) void this.connect();
    });
  }

  start() {
    window.addEventListener("offline", this.netDown);
    window.addEventListener("online", this.netUp);
    void this.connect();
  }

  stop() {
    this.stopped = true;
    window.removeEventListener("offline", this.netDown);
    window.removeEventListener("online", this.netUp);
    void this.conn.stop();
  }

  // 系统报网络断了（拔网线、断 Wi-Fi）：连接自己要等心跳超时才察觉，先锁桌，免得对着旧桌面操作。
  private netDown = () => {
    console.info(`[tactable] 房间 ${this.roomId} 网络断开，先锁桌`);
    if (this.state === "online") this.setState("reconnecting");
  };

  // 网络回来：连接没断就重新进房，拿最新桌面、核对没回音的操作再放开；已经断了的马上再连，不等下一次重试（最长 5 秒）。
  private netUp = () => {
    console.info(`[tactable] 房间 ${this.roomId} 网络恢复`);
    if (this.state !== "reconnecting") return;
    if (this.conn.state === Connected) void this.enter();
    // 停掉自动重连，onclose 里从头再连；自己那轮重试正等着的，直接叫醒。
    else if (this.conn.state === Reconnecting) void this.conn.stop();
    else this.wake();
  };
  private wake = () => {};

  /** 建连接再进房。服务器没起来、网络不通时按间隔一直试。 */
  private async connect() {
    for (let n = 0; !this.stopped; n++) {
      this.setState(this.last || n > 0 ? "reconnecting" : "connecting");
      try {
        await this.conn.start();
      } catch {
        if (this.stopped) return;
        await Promise.race([sleep(retryDelay(n)), new Promise<void>((r) => (this.wake = r))]);
        continue;
      }
      await this.enter();
      return;
    }
  }

  /** 进房中的那一次。自动重连和网络恢复可能同时要进房，合成一次，免得补发没回音的操作时被另一次提前放开操作。 */
  private entering: Promise<void> | null = null;
  private enter() {
    return (this.entering ??= this.join().finally(() => (this.entering = null)));
  }

  private async join() {
    let view: TableView;
    try {
      view = await this.conn.invoke<TableView>("JoinRoom", this.roomId, this.playerId, this.nickname);
    } catch (e) {
      // 进房途中又断了：自动重连成功后会再进一次。
      if (this.conn.state !== Connected || this.stopped) return;
      this.fail(reason(e));
      return;
    }
    console.info(`[tactable] 房间 ${this.roomId} 进房 座位 ${view.you ?? "旁观"} 序号 ${view.seq}`);
    this.show(view);
    if (await this.settleUnsure()) this.setState("online");
  }

  private fail(message: string) {
    console.warn(`[tactable] 房间 ${this.roomId} 进房失败：${message}`);
    this.end(message);
  }

  /** 不再连这个房间：没回音的操作按失败结束，状态改成 offline（桌面锁住）。 */
  private end(message: string) {
    this.failure = message;
    this.unsure.splice(0).forEach((u) => u.reject(new Error(message)));
    this.setState("offline");
    this.stop();
  }

  /** 本连接收到过的最大视图顺序号（#904）和它属于哪条连接：重连后连接 id 变了，从头比。 */
  private order: { conn: string | null; n: number } = { conn: null, n: -1 };

  private show(v: TableView) {
    // 服务器给每条连接的视图编了顺序号（#904）：进房响应可能比之后的推送晚到，同序号的待选、聊天、座位更新也分得清新旧。
    // 只认本连接里更新的那份；旧连接的迟到消息到不了新连接，重连后按新连接从头比。
    // 旧服务器没有顺序号，按桌面序号丢旧的，同序号的照收。
    if (v.viewOrder != null) {
      const conn = this.conn.connectionId;
      if (conn === this.order.conn && v.viewOrder <= this.order.n) return;
      this.order = { conn, n: v.viewOrder };
    } else if (this.last && v.seq < this.last.seq) return;
    this.last = v;
    this.viewListeners.forEach((f) => f(v));
  }

  /**
   * 断线时没回音的操作，按刚拿到的桌面判断：每个生效的操作都会以自己的座位记一条新序号的日志
   * （剧本跟着的动作同一序号），数一下自己生效了几步。没生效的，如果桌面在那之后没人动过，
   * 补发就等于晚到一会儿，直接补发；有人动过就不补，交给玩家看过桌面再决定。
   * 带 requestId 的待选提交（#904）不数日志：对手可能已经接着操作，日志判断不了。按原请求原样重发，
   * 服务器按 requestId 去重，做过的返回当时的结果，没做过的这次才做。
   * 返回 false 表示补发途中又断了。
   */
  private async settleUnsure() {
    if (!this.unsure.length || !this.last) return true;
    const view = this.last;
    const keyed = this.unsure.filter((u) => "requestId" in u.op && u.op.requestId);
    let list = this.unsure.filter((u) => !keyed.includes(u));
    this.unsure = [];
    const keyedSeqs = new Set<number>();
    if (keyed.length) console.info(`[tactable] 房间 ${this.roomId} 断线时 ${keyed.length} 个待选提交没有回音，按原请求重发核对`);
    for (const [i, u] of keyed.entries()) {
      try {
        const r = await this.invokeDo(u.op);
        if (r.ok && r.seq != null) keyedSeqs.add(r.seq);
        u.resolve(r);
      } catch (e) {
        if (this.conn.state === Connected) {
          u.reject(e);
          continue;
        }
        this.unsure.push(...keyed.slice(i), ...list);
        return false;
      }
    }
    if (!list.length) return true;
    const from = Math.max(list[0].base, this.acked);
    // 待选提交记下的序号不算进普通操作里。
    const mine = [...new Set(view.log.filter((l) => l.seq > from && l.seat === view.you && !keyedSeqs.has(l.seq)).map((l) => l.seq))].sort((a, b) => a - b);
    list.slice(0, mine.length).forEach((u, i) => u.resolve({ ok: true, seq: mine[i] }));
    list = list.slice(mine.length);
    if (!list.length) return true;
    console.info(`[tactable] 房间 ${this.roomId} 断线时 ${mine.length} 步已生效，${list.length} 步没生效`);
    if (view.seq > (mine.at(-1) ?? from)) {
      list.forEach((u) => u.resolve({ ok: false, error: "断线时这步没有生效，桌面已经有变化，看一眼再重做" }));
      return true;
    }
    for (const [i, u] of list.entries()) {
      try {
        u.resolve(await this.invokeDo(u.op));
      } catch (e) {
        if (this.conn.state === Connected) {
          u.reject(e);
          continue;
        }
        const base = Math.max(view.seq, this.acked);
        this.unsure.push(...list.slice(i).map((x) => ({ ...x, base })));
        return false;
      }
    }
    return true;
  }

  private async invokeDo(op: Op) {
    const r = await this.conn.invoke<Result>("Do", op);
    if (r.ok && r.seq != null) this.acked = Math.max(this.acked, r.seq);
    return r;
  }

  private setState(s: ConnectionState) {
    if (s === this.state) return;
    this.state = s;
    this.stateListeners.forEach((f) => f(s));
  }

  onView(f: (v: TableView) => void) {
    this.viewListeners.add(f);
    return () => this.viewListeners.delete(f);
  }
  onPing(f: (p: { seat: Seat | null; x: number; y: number }) => void) {
    this.pingListeners.add(f);
    return () => this.pingListeners.delete(f);
  }
  onState(f: (s: ConnectionState) => void) {
    this.stateListeners.add(f);
    return () => this.stateListeners.delete(f);
  }

  do = once((op) => this.submit(op));

  private async submit(op: Op): Promise<Result> {
    // 恢复完之前不发：界面这时是锁着的，这里挡住快捷键之类漏过来的。
    if (this.state !== "online") return { ok: false, error: "正在重新连接，这步没有发出" };
    const base = Math.max(this.last?.seq ?? -1, this.acked);
    try {
      return await this.invokeDo(op);
    } catch (e) {
      if (this.conn.state === Connected) throw e;
      // 发出去后断线，服务器可能已经做了：先挂着，进房拿到最新桌面再判断。
      console.info(`[tactable] 房间 ${this.roomId} 操作 ${op.type} 断线时没有回音，等恢复后核对`);
      return new Promise<Result>((resolve, reject) => this.unsure.push({ op, base, resolve, reject }));
    }
  }
  takeSeat(seat: Seat) {
    return this.conn.invoke<Result>("TakeSeat", seat);
  }
  leaveSeat() {
    return this.conn.invoke<Result>("LeaveSeat");
  }
  queryReach(figureId: string, mp: number) {
    return this.conn.invoke<{ cells: ReachCell[] }>("QueryReach", figureId, mp);
  }
  queryMeasure(from: MeasureTarget, to: MeasureTarget) {
    return this.conn.invoke<Measure>("QueryMeasure", from, to);
  }
  ping(x: number, y: number) {
    if (this.state === "online") void this.conn.send("Ping", x, y).catch(() => {});
  }
  chat(text: string) {
    if (this.state === "online") void this.conn.send("Chat", text).catch(() => {});
  }
}
