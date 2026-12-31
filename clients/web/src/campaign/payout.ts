// 任务结算的账：每一笔从哪来、给谁、多少，一笔只列一次。
// 服务器逐笔列了的（resourceGrants、cardGrants、agendaDrawGrants）照着列；没逐笔列的看前后两份存档差多少；结算时手动改过的单独一笔。

import type { CampaignSide, CampaignSides, ChoiceView, Seat, TableView, UnitDef } from "../api/types";
import { faceOf } from "../table/activation";
import { zhName } from "../table/labels";
import type { HeroEnd } from "./BridgeEnd";
import { needsHero, RESOURCE_NAME } from "./Preparation";
import { rewardLines, type CardGrant, type ResourceGrant, type RewardPreview, type RewardRecipient } from "./story";

export type PayRow = {
  id: string;
  /** 数目：“+100”“+1 件”。奖励牌没有。 */
  amount?: string;
  /** 数目是什么：信用点、经验值、一件物品的名字。 */
  label?: string;
  /** 这笔怎么来的，服务器给了叫法才有。 */
  from?: string;
  /** 补给箱：领了几个、每个多少。 */
  crates?: { count: number; each?: number };
  /** 奖励牌。还没定拿哪张时把候选都列出来。 */
  cardIds?: string[];
  count?: number;
  /** 这张奖励牌怎么发的说明。 */
  note?: string;
  /** 下次整备多抽几张议程；optional 是到时候可以不抽。 */
  draws?: number;
  optional?: boolean;
  /** 永久取得的单位。 */
  unitId?: string;
  /** 发给哪几名英雄；空的归这一方。 */
  heroIds: string[];
  /** later 是延后到下次，asking 是还没选定。都没入这次的账。 */
  state?: "later" | "asking";
  /** 手动改过：原来是多少；整笔都是手动加减的是空串。 */
  was?: string;
};

type Values = CampaignSide["values"];
const rowOf = (values: Values, g: ResourceGrant, heroId: string | null) => values.find((v) => v.resource === g.resource && (v.heroId ?? null) === heroId);
const signed = (n: number) => (n > 0 ? `+${n}` : String(n));
const waiting = (g: CardGrant | ResourceGrant) => Boolean(g.chooseHero);

/** 把几笔加进一方的余额行。这一方还没有这一行时照 like 的叫法新开一行。 */
function credit(side: CampaignSide, grants: { g: ResourceGrant; heroId: string | null }[], like: CampaignSide): CampaignSide {
  const values = side.values.map((v) => ({ ...v }));
  for (const { g, heroId } of grants) {
    const row = rowOf(values, g, heroId);
    if (row) row.value += g.amount;
    else values.push({ ...(rowOf(like.values, g, heroId) ?? { name: RESOURCE_NAME[g.resource], resource: g.resource, ...(heroId ? { heroId } : {}) }), value: g.amount });
  }
  return { ...side, values };
}

/** 从 from 改到 to 手动动了哪些：整行删掉的也算。 */
function edits(from: CampaignSide, to: CampaignSide) {
  const same = (a: { name: string; group?: string | null }) => (b: { name: string; group?: string | null }) => a.name === b.name && (a.group ?? "") === (b.group ?? "");
  return rewardLines(from, {
    values: [...to.values, ...from.values.filter((v) => !to.values.some(same(v))).map((v) => ({ ...v, value: 0 }))],
    items: [...to.items, ...from.items.filter((v) => !to.items.some(same(v))).map((v) => ({ ...v, count: 0 }))],
  });
}

/** 去处不同、别的都一样的几笔并成一笔：“每名英雄 +1”不写四遍。 */
function merged(rows: PayRow[]): PayRow[] {
  const out = new Map<string, PayRow>();
  for (const r of rows) {
    const key = r.heroIds.length ? JSON.stringify([r.amount, r.label, r.from, r.cardIds, r.count, r.note, r.state]) : r.id;
    const had = out.get(key);
    if (had && !had.heroIds.includes(r.heroIds[0])) had.heroIds.push(...r.heroIds);
    else out.set(had ? r.id : key, { ...r, heroIds: [...r.heroIds] });
  }
  return [...out.values()];
}

/**
 * 双方这一关各得什么。没结算时 after 不传，按预填算；结算后 before、after 是存档记下的前后两份，
 * preview 是当时的预填（旧记录可能不全）。
 */
export function payout(at: { before: CampaignSides; after?: CampaignSides | null; preview?: Partial<RewardPreview> | null; perCrate?: number }): Record<Seat, PayRow[]> {
  const { before, after, preview, perCrate } = at;
  const one = (seat: Seat): PayRow[] => {
    const grants = (preview?.resourceGrants ?? []).filter((g) => g.seat === seat);
    const plan = preview?.sides?.[seat] ?? null;
    const final = after?.[seat] ?? null;
    const like = final ?? plan ?? before[seat];
    // 预填的余额里已经有的：去处定了、也不用再问延不延后的。
    const inPlan = grants.filter((g) => !g.deferred && !waiting(g) && !g.mayDefer);
    const late = grants.filter((g) => !g.deferred && !inPlan.includes(g)).sort((a, b) => b.amount - a.amount);
    // 结算时在弹窗里选的人没记进预填，看哪名英雄多出了这么多。
    const given: { g: ResourceGrant; heroId: string | null }[] = [];
    if (final && plan)
      for (const g of late) {
        const now = credit(plan, given, like);
        const to = waiting(g) ? final.values.find((v) => v.resource === g.resource && v.heroId && v.value - (rowOf(now.values, g, v.heroId)?.value ?? 0) >= g.amount)?.heroId : (g.heroId ?? null);
        if (to !== undefined) given.push({ g, heroId: to });
      }
    const known = [...inPlan.map((g) => ({ g, heroId: g.heroId ?? null })), ...given];
    const planned = plan && credit(plan, given, like);
    const rest = planned ?? final;

    const money = grants.flatMap((g): PayRow[] => {
      const crates = g.id === "supply-crates" && g.crateCount != null ? { count: g.crateCount, each: perCrate } : undefined;
      const byRule = crates?.each === undefined ? g.amount : crates.count * crates.each;
      if (!g.amount && !byRule) return [];
      const heroId = given.find((x) => x.g === g)?.heroId ?? g.heroId;
      return [
        {
          id: g.id,
          amount: signed(g.amount),
          label: RESOURCE_NAME[g.resource],
          from: g.label ?? undefined,
          crates,
          heroIds: heroId ? [heroId] : [],
          state: g.deferred ? "later" : waiting(g) && !final ? "asking" : undefined,
          was: byRule === g.amount ? undefined : signed(byRule),
        },
      ];
    });
    const cards = (preview?.cardGrants ?? [])
      .filter((g) => g.seat === seat)
      .map((g): PayRow => ({ id: g.id, cardIds: g.options ?? [g.cardDefId], count: g.count, note: g.note ?? undefined, heroIds: g.heroId ? [g.heroId] : [], state: g.deferred ? "later" : !final && (g.options || waiting(g)) ? "asking" : undefined }));
    const units = seat === "p1" ? (preview?.earnedVillainUnitDefIds ?? []).map((id): PayRow => ({ id: `unit:${id}`, unitId: id, heroIds: [] })) : [];
    // 来由常常就叫“额外议程牌”，和“多抽几张议程”是一句话，不写第二遍。
    const draws = (preview?.agendaDrawGrants ?? [])
      .filter((g) => g.seat === seat)
      .map((g, i): PayRow => ({ id: `draw:${i}`, draws: g.amount, from: g.label?.includes("议程") ? undefined : (g.label ?? undefined), optional: Boolean(g.optional), heroIds: [] }));
    const other = rest ? rewardLines(credit(before[seat], known, like), rest).map((l, i): PayRow => ({ id: `rest:${i}:${l.label}`, amount: l.delta, label: l.label, heroIds: [] })) : [];
    const byHand = final && planned ? edits(planned, final).map((l, i): PayRow => ({ id: `hand:${i}:${l.label}`, amount: l.delta, label: l.label, heroIds: [], was: "" })) : [];
    return [...merged(money), ...other, ...byHand, ...merged(cards), ...draws, ...units].sort((a, b) => Number(a.state === "later") - Number(b.state === "later"));
  };
  return { p1: one("p1"), p2: one("p2") };
}

/** 合成一个总数的几笔，各是多少、怎么来的。 */
export type PayPart = Pick<PayRow, "amount" | "from" | "crates">;
/**
 * 同一样东西、给同一批人的几笔合成一个总数，各笔的来处留在 parts 里：两个一样的“+400 信用点”摆在一起，看着像写重了。
 * 还没定的、延后的、手动改过的仍单独一笔，旁边那句话不能丢；几件物品、奖励牌不是数目，也不合。
 */
export function summed(rows: PayRow[]): (PayRow & { parts?: PayPart[] })[] {
  const out: (PayRow & { parts?: PayPart[] })[] = [];
  for (const r of rows) {
    const plain = (x: PayRow) => /^[+-]\d+$/.test(x.amount ?? "") && !x.state && x.was === undefined;
    const at = plain(r) ? out.findIndex((x) => plain(x) && x.label === r.label && x.heroIds.join() === r.heroIds.join()) : -1;
    if (at < 0) out.push(r);
    else out[at] = { ...out[at], amount: signed(Number(out[at].amount) + Number(r.amount)), parts: [...(out[at].parts ?? [out[at]]), r] };
  }
  return out;
}

/** 奖励牌的说明值不值得写：整句只讲谁拿哪张的，牌名和头像已经说清了，不写；多出条件、限期这类话的才写。 */
export const tellsMore = (note: string) => !/^[^，；。]*(获得|交给)[^，；。]*。?$/.test(note.trim());

/**
 * 奖励牌怎么发的说明（“选一名英雄获得某牌”“获得此奖励牌”）也混在备注里，牌摆在账上就不再写；别的备注原样留着。
 * hung 是牌自己带的那几句，照着去掉；旧存档没有，看文字认。
 */
export const extraNotes = (notes: string[], listed: string[], hung: string[] = []) =>
  hung.length ? notes.filter((n) => !hung.includes(n)) : notes.filter((n) => !listed.length || !(n.includes("奖励牌") || listed.some((name) => n.includes(name))));

/** 正在分的东西：一张奖励牌，或者几点经验值、信用点。 */
export type Prize = { cardId: string } | { amount: string; label: string };
const prizeOf = (g: CardGrant | ResourceGrant): Prize => ("cardDefId" in g ? { cardId: g.cardDefId } : { amount: signed(g.amount), label: RESOURCE_NAME[g.resource] });

/** 服务器这会儿问的是哪一笔：候选旁边摆出正在分的东西。旧待选没写是哪笔，按服务器问的顺序找，对不上问句的不摆。 */
export function askedGrant(preview: RewardPreview | null, { grantId, prompt = "" }: Pick<ChoiceView, "grantId" | "prompt">, cardName: (id: string) => string): Prize | null {
  if (grantId) {
    const g = [...(preview?.cardGrants ?? []), ...(preview?.resourceGrants ?? [])].find((x) => x.id === grantId);
    return g ? prizeOf(g) : null;
  }
  const open = (g: CardGrant | ResourceGrant) => !g.deferred && (waiting(g) || g.mayDefer);
  const card = preview?.cardGrants?.find(open);
  if (card) return prompt.includes(cardName(card.cardDefId)) ? prizeOf(card) : null;
  const money = preview?.resourceGrants?.find(open);
  return money && prompt.includes(String(money.amount)) ? prizeOf(money) : null;
}

/** 选好的“给谁”：奖励编号 → 英雄编号。 */
export type Picks = Record<string, string>;
type Grants = Pick<Partial<RewardPreview>, "cardGrants" | "resourceGrants">;

/** 手动宣布的结局，服务器不逐笔来问给谁。按它问的顺序（先牌后数目）找下一笔还没定的。 */
export function nextGrant(grants: Grants, picks: Picks): { id: string; prize: Prize } | null {
  const g = [...(grants.cardGrants ?? []), ...(grants.resourceGrants ?? [])].find((g) => needsHero(g) && !picks[g.id]);
  return g ? { id: g.id, prize: prizeOf(g) } : null;
}

/** 把选好的人填回预填，和服务器问完写回的一样：写上给谁，数目加进那名英雄的余额。 */
export function assigned(preview: RewardPreview, picks: Picks): RewardPreview {
  const done = (g: CardGrant | ResourceGrant) => needsHero(g) && Boolean(picks[g.id]);
  const fill = <G extends CardGrant | ResourceGrant>(g: G): G => (done(g) ? { ...g, heroId: picks[g.id], chooseHero: null, mayDefer: false } : g);
  const paid = (seat: Seat) => (preview.resourceGrants ?? []).filter((g) => g.seat === seat && done(g)).map((g) => ({ g, heroId: picks[g.id] }));
  const side = (seat: Seat) => credit(preview.sides[seat], paid(seat), preview.sides[seat]);
  return { ...preview, sides: { p1: side("p1"), p2: side("p2") }, cardGrants: preview.cardGrants?.map(fill), resourceGrants: preview.resourceGrants?.map(fill) };
}

/** 随结算一起交的“给谁”。没有要选的就是空的；延后的不交。 */
export function recipientsOf(grants: Grants, picks: Picks): { cardRecipients?: RewardRecipient[]; resourceRecipients?: RewardRecipient[] } {
  const to = (list: (CardGrant | ResourceGrant)[] | null | undefined) => (list ?? []).filter(needsHero).map((g) => ({ grantId: g.id, heroId: picks[g.id] }));
  const [cardRecipients, resourceRecipients] = [to(grants.cardGrants), to(grants.resourceGrants)];
  return { ...(cardRecipients.length ? { cardRecipients } : {}), ...(resourceRecipients.length ? { resourceRecipients } : {}) };
}

/** 英雄打完是什么样子：退出、负伤（翻面后伤害会清掉，也算）、受了几点伤。编号是战役里的英雄编号，奖励按它发。 */
export function heroEnds(view: TableView, units: UnitDef[]): HeroEnd[] {
  return view.figures.flatMap((f): HeroEnd[] => {
    const unit = units.find((u) => u.id === f.unitDefId);
    if (f.owner !== "p2" || unit?.strain == null) return [];
    const fate = f.flags.withdrawn || f.defeated ? "退出" : f.flags.wounded ? "负伤" : f.damage > 0 ? `受伤 ${f.damage}` : null;
    return [{ id: view.groups.find((g) => g.id === f.groupId)?.heroId ?? f.id, name: zhName(unit), image: faceOf(unit, f)?.image ?? unit.image, fate }];
  });
}
