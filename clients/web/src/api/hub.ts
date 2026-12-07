import * as signalR from "@microsoft/signalr";
import type { Measure, MeasureTarget, Op, ReachCell, Result, Seat, TableView } from "./types";

export type ConnectionState = "connecting" | "online" | "reconnecting" | "offline";

/**
 * 一个房间的 SignalR 连接。服务器每次状态变化都推一份完整的 TableView，
 * 前端只负责显示和发操作，不在本地推算状态。
 */
export class TableClient {
  private conn: signalR.HubConnection;
  private viewListeners = new Set<(v: TableView) => void>();
  private pingListeners = new Set<(p: { seat: Seat | null; x: number; y: number }) => void>();
  private stateListeners = new Set<(s: ConnectionState) => void>();
  state: ConnectionState = "connecting";

  constructor(
    private readonly roomId: string,
    private readonly playerId: string,
    private readonly nickname: string,
  ) {
    this.conn = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/table")
      .withAutomaticReconnect([0, 1000, 3000, 5000, 10000, 20000])
      .build();
    this.conn.on("View", (v: TableView) => this.viewListeners.forEach((f) => f(v)));
    this.conn.on("Pinged", (p: { seat: Seat | null; x: number; y: number }) => this.pingListeners.forEach((f) => f(p)));
    this.conn.onreconnecting(() => this.setState("reconnecting"));
    // 重连后连接 id 变了，要重新 JoinRoom，服务器按 playerId 恢复座位并推最新状态。
    this.conn.onreconnected(() => {
      void this.join().then(() => this.setState("online"));
    });
    this.conn.onclose(() => this.setState("offline"));
  }

  async start(): Promise<TableView> {
    this.setState("connecting");
    await this.conn.start();
    const view = await this.join();
    this.setState("online");
    return view;
  }

  stop() {
    void this.conn.stop();
  }

  private async join(): Promise<TableView> {
    const view = await this.conn.invoke<TableView>("JoinRoom", this.roomId, this.playerId, this.nickname);
    this.viewListeners.forEach((f) => f(view));
    return view;
  }

  private setState(s: ConnectionState) {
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

  do(op: Op) {
    return this.conn.invoke<Result>("Do", op);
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
    return this.conn.send("Ping", x, y);
  }
  chat(text: string) {
    return this.conn.send("Chat", text);
  }
}
