// 把剧本事件的触发条件写成一句中文，给指挥官方的“剧本”用。条件的写法见 CONTRACT 第 11 节。
// 只负责说清楚，不判断条件成不成立；哪些已经触发看服务器给的 story.events。

import type { ContentPackage, Seat, TableView } from "../api/types";
import { sideName, storyZh, type MissionScript, type ScriptCondition, type ScriptEvent, type Storybook } from "./story";

/** 能翻的剧本：只认指挥官方。英雄方和旁观者的视图里服务器本来就不带，这里再按座位挡一道。 */
export const scriptFor = (view: TableView): MissionScript | null => (view.you === "p1" && view.story?.script?.events?.length ? view.story.script : null);

type Named = { name?: string | null; nameZh?: string | null };
const nameOf = (x: Named | undefined) => x?.nameZh?.trim() || x?.name?.trim() || "";
const quote = (s: string) => `「${s}」`;

export type ScriptWords = ReturnType<typeof scriptWords>;

/** 剧本里各种编号对应的叫法。 */
export function scriptWords(script: MissionScript, pkg: ContentPackage, book: Storybook | null) {
  const stages = script.mapStages ?? [];
  const regions = new Map([...stages.flatMap((s) => s.regions ?? []), ...(script.regions ?? [])].map((r) => [r.id, r]));
  const doors = new Map([...stages.flatMap((s) => s.doors ?? []), ...(script.doors ?? [])].map((d) => [d.id, d]));
  const events = new Map((script.events ?? []).map((e) => [e.id, e]));
  const groups = new Map((script.setup?.groups ?? []).map((g) => [g.ref, g.unitDefId]));
  const trackers = new Map((script.setup?.trackers ?? []).map((t) => [t.id, t]));
  // 标记的叫法：开局的在 script.tokens，剧情中途放的在放置动作里；自己没起名的用标记种类的名字。
  const tokens = new Map<string, Named & { defId?: string | null }>();
  for (const a of (script.events ?? []).flatMap((e) => e.actions ?? [])) if (a.type === "token.place" && a.ref) tokens.set(a.ref, a);
  for (const t of script.tokens ?? []) tokens.set(t.ref, t);
  const kind = (id: string | null | undefined) => nameOf(pkg.tokens.find((t) => t.id === id));
  const unit = (id: string | null | undefined) => nameOf(pkg.units.find((u) => u.id === id));
  return {
    side: (seat: string | null | undefined) => (seat === "p1" || seat === "p2" ? sideName(book, seat as Seat) : ""),
    region: (id: string | null | undefined) => quote(nameOf(regions.get(id ?? "")) || "指定区域"),
    door: (id: string | null | undefined) => (id ? nameOf(doors.get(id)) || "指定的门" : "任意一扇门"),
    event: (id: string | null | undefined) => quote(nameOf(events.get(id ?? "")) || "另一段剧情"),
    tracker: (id: string | null | undefined) => (id === "threat" ? "威胁值" : id === "threat-level" ? "威胁等级" : (trackers.has(id ?? "") && nameOf(trackers.get(id!)) ? quote(nameOf(trackers.get(id!))) : "剧本计数")),
    unit,
    group: (ref: string | null | undefined) => unit(groups.get(ref ?? "")) || "指定的部署组",
    kind,
    token: (ref: string) => nameOf(tokens.get(ref)) || kind(tokens.get(ref)?.defId) || "任务标记",
    stage: (id: string | null | undefined) => stages.findIndex((s) => s.id === id) + 2,
  };
}

/** 一组标记：一两种名字写出来，同名的写个数。 */
function tokensText(w: ScriptCondition, words: ScriptWords): string {
  if (!w.refs?.length) return words.kind(w.defId) || "任务标记";
  const names = [...new Set(w.refs.map(words.token))];
  if (names.length === w.refs.length || names.length > 1) return names.length > 3 ? `${names.slice(0, 2).join("、")}等 ${w.refs.length} 个标记` : names.join("、");
  return `${w.refs.length} 个${names[0]}`;
}

/** 汉字和数字之间留一个空格，和界面别处一致。 */
const spaced = (s: string) => s.replace(/([\u4e00-\u9fff」）])(\d)/g, "$1 $2").replace(/(\d)([\u4e00-\u9fff「（])/g, "$1 $2");

/** 几个条件都要成立：重复的只说一次，“之后”后面不用再说“且”。 */
const joinAll = (parts: string[]) => [...new Set(parts.filter(Boolean))].reduce((a, b) => (a ? `${a}，${a.endsWith("之后") ? "" : "且"}${b}` : b), "");

const COMPARE: Record<string, string> = { eq: "正好", gte: "至少", lte: "最多", gt: "多于", lt: "少于" };

function whoText(w: ScriptCondition, words: ScriptWords): string {
  const s = w.selector ?? {};
  const base = s.groupRef
    ? words.group(s.groupRef)
    : s.unitDefId
      ? words.unit(s.unitDefId) || "指定单位"
      : s.heroes
        ? "英雄"
        : s.seat
          ? `${words.side(s.seat)}棋子`
          : "棋子";
  const holding = s.carryingRef ? `拿着${words.token(s.carryingRef)}的` : s.claimedRef ? `取走${words.token(s.claimedRef)}的` : "";
  const state = [s.heroRole && "指定的", s.onMap && "在场的", s.wounded === true && "负伤的", s.wounded === false && "没负伤的", s.mobile && "有机动的"].filter(Boolean).join("");
  return `${s.match === "all" ? "全体" : ""}${state}${holding}${base}`;
}

function figureText(w: ScriptCondition, words: ScriptWords): string {
  const who = whoText(w, words);
  const place = w.regionId ? words.region(w.regionId) : w.refs?.length ? tokensText(w, words) : "";
  const at = w.within ? `在${place} ${w.within} 格内` : w.regionId ? `在${place}里` : `在${place}那一格`;
  const seat = words.side(w.seat);
  const say: Record<string, string> = {
    inside: `${who}${at}`,
    entered: w.within ? `${who}走到${place} ${w.within} 格内` : `${who}进入${place}`,
    adjacent: `${who}与${place}相邻`,
    lineOfSight: `${place}看得到${who}`,
    deployed: `${who}部署上场`,
    defeated: `${who}被击败`,
    wounded: `${who}负伤`,
    withdrawn: `${who}退出任务`,
    evacuated: `${who}撤离`,
    setAside: `${who}被放在一旁`,
    interacted: `${seat || "有棋子"}与${who}互动`,
    heroCardsReleased: `${who}拿回装备`,
  };
  const text = say[w.state ?? ""] ?? `${who}满足条件`;
  if (!w.op || typeof w.value !== "number") return text;
  if (w.value === 0 && w.op !== "gte") return `没有${text}`;
  return `${text}的${COMPARE[w.op] ?? ""} ${w.value} 名`;
}

const REMOVED: Record<string, string> = { destroyed: "被摧毁", claimed: "被拿走", disarmed: "被拆除", removed: "被移除" };

function tokenText(w: ScriptCondition, words: ScriptWords): string {
  const what = tokensText(w, words);
  const total = w.refs?.length ?? 0;
  // 要求的个数：全部都要、其中几个，或按种类数在场几个。
  const n = w.minCount ?? 0;
  const some = n > 1 || total > 1 ? (n && n === total ? `${what}全部` : total > 1 ? `${what}中${n > 1 ? `有 ${n} 个` : "有一个"}` : `${n} 个${what}`) : what;
  const seat = words.side(w.seat);
  const near = w.nearby ? `，${w.nearby.distance} 格内有${words.unit(w.nearby.figure?.unitDefId) || `${words.side(w.nearby.figure?.seat)}棋子`}` : "";
  const say: Record<string, string> = {
    interacted: `${seat}与${total > 1 ? what + "之一" : what}互动${near}`,
    checked: `${what}的检定${w.passed == null ? "结束" : w.passed ? "通过" : "失败"}`,
    removed: `${some}${REMOVED[w.reason ?? ""] ?? "离场"}`,
    present: `${some}在场`,
    faceUp: `${some}已翻开`,
    flipped: `${some}翻开`,
    controlled: `${seat || "一方"}控制${some}`,
    entered: `${some}进入${words.region(w.regionId)}`,
    inside: `${some}在${w.regionId ? words.region(w.regionId) : "指定位置"}里`,
    pickedUp: `${some}被拿起`,
    carried: `${some}有人拿着`,
    attached: `${some}附在部署组上`,
    adjacent: `${some}与${tokensText({ ...w, refs: w.adjacentToRefs }, words)}相邻`,
  };
  return say[w.state ?? ""] ?? `${some}满足条件`;
}

const DOOR: Record<string, string> = { opened: "打开", open: "开着", closed: "关着", removed: "被移除", interacted: "被互动" };
const TIMING: Record<string, string> = {
  "round.start": "回合开始",
  "round.status": "进入状态阶段",
  "round.end": "回合结束",
  "activation.start": "一次激活开始",
  "activation.end": "一次激活结束",
  "action.after": "一个行动结束",
  "figure.defeated": "有棋子被击败",
  "deploy.windowClosed": "这次部署完成",
  "rest.after": "英雄休息后",
};
const ROUND: Record<string, string> = { start: "开始", end: "结束", statusStart: "进入状态阶段" };

const bracket = (s: string) => (s.includes("，") && !/^（[^（）]*）$/.test(s) ? `（${s}）` : s);

/** 一个条件说成半句话，后面能接“时”。只和内部流程有关、对人没有意义的条件返回空。 */
function clause(w: ScriptCondition, words: ScriptWords): string {
  switch (w.type) {
    case "all":
      // “或”套在“且”里时括起来，免得读错范围。
      return joinAll((w.conditions ?? []).map((c) => (c.type === "any" ? bracket(clause(c, words)) : clause(c, words))));
    case "any": {
      const list = [...new Set((w.conditions ?? []).map((c) => (c.type === "all" ? bracket(clause(c, words)) : clause(c, words))).filter(Boolean))];
      return list.length > 1 ? list.join("，或") : (list[0] ?? "");
    }
    case "not":
      return w.condition ? negative(w.condition, words) : "";
    case "round": {
      const when = ROUND[w.timing ?? ""] ?? "";
      if (w.rounds?.length) return `第 ${w.rounds.join("、")} 回合${when}`;
      if (w.eventId) return w.roundOffset ? `${words.event(w.eventId)}之后第 ${w.roundOffset} 回合${when}` : `${words.event(w.eventId)}触发的那一回合${when}`;
      return `回合${when}`;
    }
    case "event":
      return w.timing === "now" ? `${words.event(w.eventId)}刚触发` : w.timing === "thisRound" ? `${words.event(w.eventId)}在本回合触发` : `${words.event(w.eventId)}触发之后`;
    case "door":
      return w.count ? `第 ${w.count} 扇门第一次打开` : `${words.door(w.doorId)}${DOOR[w.state ?? ""] ?? ""}`;
    case "figure":
      return figureText(w, words);
    case "token":
      return tokenText(w, words);
    case "tracker":
      return `${words.tracker(w.id)}${w.op === "gte" ? "达到" : w.op === "lte" ? "不超过" : "为"} ${String(w.value)}`;
    case "figureDamage":
      return `${whoText(w, words)}受到的伤害${w.op === "lte" ? "不超过" : "达到"} ${String(w.value)}`;
    case "objectDamage": {
      const what = w.target?.kind === "door" ? words.door(w.target.doorId ?? w.target.ref) : words.token(w.target?.ref ?? "");
      return w.value === "health" ? `${what}生命归零` : `${what}受到的伤害达到 ${String(w.value)}`;
    }
    case "timing":
      return TIMING[w.timing ?? ""] ?? "";
    case "moveAction":
      return `${words.side(w.seat) || "棋子"}做完一次移动行动`;
    case "region":
      return `${words.region(w.regionId)}翻开`;
    case "occupied":
      return `${w.regionId ? words.region(w.regionId) : tokensText(w, words)}有棋子占着`;
    case "mapStage":
      return w.stageId === "initial" ? "还在开局地图" : `换到第 ${words.stage(w.stageId)} 张地图之后`;
    case "storySignal":
      return "对应的能力结算";
    default:
      return "";
  }
}

function negative(w: ScriptCondition, words: ScriptWords): string {
  const text = clause(w, words);
  if (!text) return "";
  if (w.type === "event") return w.timing === "thisRound" ? `${words.event(w.eventId)}本回合没触发` : `${words.event(w.eventId)}还没触发`;
  if (w.type === "door" && !w.count) return `${words.door(w.doorId)}不是${DOOR[w.state ?? ""] ?? ""}的`;
  if (w.type === "token" && w.nearby) return `${w.nearby.distance} 格内没有${words.unit(w.nearby.figure?.unitDefId) || `${words.side(w.nearby.figure?.seat)}棋子`}`;
  if (w.type === "token" && w.state === "present") return `场上没有${tokensText(w, words)}`;
  if (w.type === "figure" && !w.op && /^(inside|entered|adjacent)$/.test(w.state ?? "")) return `没有${text}`;
  if (w.type === "mapStage" && w.stageId === "initial") return "已经换过地图";
  const whole = bracket(text);
  return `并非${whole.startsWith("（") ? whole : `（${text}）`}`;
}

/** 条件里只有指挥官方自己判断的那一半吗。 */
const byHand = (w: ScriptCondition | null | undefined): boolean => w?.type === "manual" || Boolean(w?.type === "all" && w.conditions?.some(byHand));

/**
 * 一条事件什么时候触发。parent 是把它列为选项的那条事件：选项本来就在那时候选，
 * 指向上一条、和同组别的选项互斥的条件都不用再说，只留额外的要求。
 */
export function triggerText(e: Pick<ScriptEvent, "when" | "repeat">, words: ScriptWords, parent?: ScriptEvent): string {
  if (!e.when) return "";
  const siblings = parent?.choice?.options ?? [];
  const known = (w: ScriptCondition) =>
    (w.type === "event" && w.eventId === parent?.id) || (w.type === "not" && w.condition?.type === "event" && siblings.includes(w.condition.eventId ?? ""));
  const parts = (e.when.type === "all" ? (e.when.conditions ?? []) : [e.when]).filter((w) => !parent || !known(w));
  const text = joinAll(parts.map((w) => (w.type === "any" && parts.length > 1 ? bracket(clause(w, words)) : clause(w, words))));
  if (parent) return text ? spaced(`限${text}时`) : "";
  if (!text) return byHand(e.when) ? "由你判断时机" : "满足剧情条件时";
  const each = e.repeat === "eachMatch" ? "每当" : e.repeat === "perRound" && text.startsWith("回合") ? "每" : "";
  return spaced(`${each}${text}${text.endsWith("后") ? "" : "时"}${byHand(e.when) ? "，由你确认" : ""}`);
}

/** 这条事件会摆上场的部署组。 */
export const deploysText = (e: ScriptEvent, words: ScriptWords) =>
  [...new Set((e.actions ?? []).flatMap((a) => (a.type === "deploy" && a.groupRef ? words.group(a.groupRef) : [])))].join("、");

export type ScriptRow = { event: ScriptEvent; options: ScriptEvent[] };

/** 按剧本顺序排，选项并到让人选的那条下面。只给英雄方看的（连指挥官方也要瞒住）不列。 */
export function scriptRows(script: MissionScript): ScriptRow[] {
  const events = (script.events ?? []).filter((e) => e.audience !== "only:p2");
  const byId = new Map(events.map((e) => [e.id, e]));
  const asked = new Set(events.flatMap((e) => e.choice?.options ?? []));
  return events
    .filter((e) => !asked.has(e.id))
    .map((event) => ({ event, options: (event.choice?.options ?? []).flatMap((id) => byId.get(id) ?? []) }));
}

/** 剧情正文和说明常常写的是同一段话，选项的名字里也常带着效果：说过的不再说。 */
export function scriptProse(e: ScriptEvent): { title: string; story: string; hint: string } {
  const title = nameOf(e);
  const fresh = (text: string, ...said: string[]) => (text && !said.some((s) => s.includes(text)) ? text : "");
  const story = fresh(storyZh(e.story).trim(), title);
  return { title, story, hint: fresh(storyZh(e.hint).trim(), title, story) };
}
