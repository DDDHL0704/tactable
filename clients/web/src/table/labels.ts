import type { ConditionDef, Figure, Group, InstanceMarker, SurgeOption, TableView, Token, TokenDef, UnitDef } from "../api/types";

/**
 * 一项电做什么：有中文说明用中文，没有用原文，都没有就按数值拼。
 * 武器牌上的电大多只填数值，拼法和服务器待选项里的一致，状态名从内容包取。
 */
export function surgeText(s: SurgeOption, conditions: ConditionDef[] = []): string {
  const text = s.textZh?.trim() || s.text;
  if (text) return text;
  const condition = conditions.find((c) => c.id === s.condition);
  return [
    s.damage ? `+${s.damage} 伤害` : "",
    s.pierce ? `穿透 ${s.pierce}` : "",
    s.accuracy ? `+${s.accuracy} 距离` : "",
    s.blast ? `爆炸 ${s.blast}` : "",
    s.cleave ? `顺劈 ${s.cleave}` : "",
    s.recoverDamage ? `恢复 ${s.recoverDamage} 点伤害` : "",
    s.recoverStrain ? `恢复 ${s.recoverStrain} 点疲劳` : "",
    s.condition ? `${s.conditionOnAttacker ? "自身" : "目标"}获得${condition ? zhName(condition) : s.condition}` : "",
  ]
    .filter(Boolean)
    .join("，");
}

/**
 * 一次命中打了多少，骰卡和战报都用这一句。目标剩的生命不够扣，或者伤害被效果改掉、减掉时，
 * 实际扣的和结算的不一样，两个数都写，免得同一下出现两个不同的“造成”。
 */
export const damageText = (net: number, real: number) => (net === real ? `造成 ${net} 点伤害` : `结算 ${net}，实际扣 ${real}`);

/**
 * 棋子编号：标签是单位名加它在组里排第几（如“步兵 2”），地图和侧栏只要后面的数。
 * 只看末尾的数，不比对名字：改过译名的老房间照样认得出。
 */
export const figureNo = (f: Pick<Figure, "label">) => /(?:^|\s)(\d+)$/.exec(f.label.trim())?.[1] ?? f.label.trim();

/**
 * 同名组的组号（#267）：服务器的 displayLabel 是 label 后面接“（第 N 组）”。只取这段后缀，
 * 接在中文名后面，老房间里 label 还是原名时也显示中文名。不需要组号时是空串。
 */
export const groupSuffix = (x: { label: string; displayLabel?: string }) =>
  x.displayLabel?.startsWith(x.label) ? x.displayLabel.slice(x.label.length) : "";

/** 组号本身（如“第 2 组”），要和别的说明并进同一对括号时用。 */
export const groupNumber = (x: { label: string; displayLabel?: string }) => {
  const tail = groupSuffix(x).trim();
  return /^（(.+)）$/.exec(tail)?.[1] ?? tail;
};

/** 组名：单位中文名，同一方有同名组时带组号。displayLabel 不是 label 加后缀的（不该出现）就原样用。 */
export function groupName(g: Group, unit: UnitDef | undefined) {
  if (g.displayLabel && !g.displayLabel.startsWith(g.label)) return g.displayLabel;
  return (unit ? zhName(unit) : g.label) + groupSuffix(g);
}

/** 完整称呼：单位名加编号，同名组再带组号；withGroup 为 false 时不带，组号由调用方并进自己的括号。 */
export const figureName = (f: Figure | undefined, units: Map<string, UnitDef>, withGroup = true) => {
  if (!f) return "?";
  const unit = units.get(f.unitDefId);
  return `${unit ? zhName(unit) : "?"} ${figureNo(f)}${withGroup ? groupSuffix(f) : ""}`;
};

type InPlay = Pick<TableView, "groups" | "figures">;

/**
 * 名字后面不用写编号：这个单位一组只有一枚，桌上也没有另一组同名的在场（不分哪一方）。
 * 一组好几枚只剩一枚的照旧写，免得中途改口。和服务器写战报用的是同一条（GroupDisplay.InSentence）。
 */
export function isOnlyOne(f: Figure, unit: UnitDef | undefined, view: InPlay): boolean {
  const mine = view.groups.find((g) => g.id === f.groupId);
  if (unit?.figures !== 1 || !mine) return false;
  const others = new Set(view.groups.filter((g) => g.id !== mine.id && g.label === mine.label).map((g) => g.id));
  return !view.figures.some((x) => others.has(x.groupId) && x.x !== null && !x.defeated && !x.flags.withdrawn);
}

/** 句子里怎么叫这枚棋子：只有它一枚叫这个名字时不带编号，别的照 figureName。 */
export function sayFigure(f: Figure | undefined, units: Map<string, UnitDef>, view: InPlay): string {
  const unit = f && units.get(f.unitDefId);
  return unit && isOnlyOne(f, unit, view) ? zhName(unit) : figureName(f, units);
}

type Named = { name: string; nameZh?: string | null };

/** 显示名：内容包给了中文名就用中文名，没给用原名。 */
export const zhName = (d: Named) => d.nameZh?.trim() || d.name;

/** 悬停提示：显示的是中文名时提示原名；没有中文名返回 undefined，不加提示。 */
export const origName = (d: Named | undefined) => (d && d.nameZh?.trim() && d.nameZh.trim() !== d.name ? d.name : undefined);

/** 标记物显示名：翻开、标签没被玩家改过（还是定义里的原名）时用定义的中文名。 */
export function tokenName(t: Token, def: TokenDef | undefined) {
  return def && t.faceUp && t.label === def.name ? zhName(def) : t.label;
}

/**
 * 翻到背面、但自己知道是什么的标记物（遭遇战里翻面，或者指挥官看自己的暗面标记）。
 * 内容包只配正面图，背面统一画成灰色的同一个标记；身份对自己保密的（defId 为空）才画问号。
 */
export const isTokenBack = (t: Token) => !t.faceUp && t.defId !== null;
export const TOKEN_BACK = "#8d929b";

/**
 * 标记物朝上的这一面怎么画（#272）。翻开的画正面的颜色和图。翻到背面时：
 * - 内容包配了背面图，画背面图，底色取背面颜色，谁看都一样；
 * - 只配了背面颜色，换成这个底色，其余同默认背面；
 * - 都没配，画默认背面：灰底，自己知道是什么的把正面图去色压暗（dim）或写名字头一个字，身份保密的写问号。
 * known 为 false 时不显示正面信息。
 */
/** 标记写成“充能标记 ×2”（#276）；几种标记用顿号连起来，给悬停提示用。 */
export const markerText = (m: InstanceMarker) => `${m.label} ×${m.count}`;
export const markersText = (markers: InstanceMarker[] | undefined) => (markers ?? []).map(markerText).join("、");
/** 几种标记加起来一共几枚，地图上的小菱形写这个数。 */
export const markerTotal = (markers: InstanceMarker[] | undefined) => (markers ?? []).reduce((n, m) => n + m.count, 0);

export function tokenLook(t: Token, def: TokenDef | undefined, fallback = "#aaa") {
  if (t.faceUp) return { color: t.color ?? def?.color ?? fallback, image: def?.image ?? undefined, known: true, dim: false };
  const known = isTokenBack(t);
  if (t.backImage) return { color: t.backColor ?? TOKEN_BACK, image: t.backImage, known, dim: false };
  // 双面标记（#1092）朝下只是另一面，谁都知道是什么：底色用背面颜色，写名字头一个字，不压暗正面图。
  if (def?.twoSided) return { color: t.backColor ?? TOKEN_BACK, image: undefined, known: true, dim: false };
  // 没有正面身份的自定义标记（defId 为空、也没配背面）翻过去还是原来的颜色，只是写问号。
  const color = t.backColor ?? (known ? TOKEN_BACK : (t.color ?? def?.color ?? fallback));
  return { color, image: known ? (def?.image ?? undefined) : undefined, known, dim: known };
}

// 属性检定的三种属性，名字照术语表；内容包里别的键原样显示。
export const ATTRIBUTE_NAMES: Record<string, string> = { strength: "力量", insight: "洞察", tech: "技术" };
// 合并检定（几项属性一起掷）服务器把名字写成“insight + tech”，逐项翻。
export const attributeName = (key: string | null | undefined) =>
  key ? key.split(/\s*\+\s*/).map((k) => ATTRIBUTE_NAMES[k] ?? k).join(" + ") : "属性";

/**
 * 状态悬停时的说明：用内容包里的中文牌面，去掉最后引号里的台词，只留效果（“有害状态。你无法攻击……”）。
 * 内容包没写效果时，说明这个按钮做什么。
 */
export function conditionTip(c: ConditionDef, on: boolean): string {
  const text = c.textZh?.split(/[「“]/)[0].replace(/[【】]/g, "").replace(/\s+/g, " ").trim();
  return text || (on ? "点一下去掉这个状态" : "点一下给这个棋子加上这个状态");
}

/** 第一次见会问是什么的词，点开就看这一句（Words.tsx）。专注、眩晕这些状态照内容包的牌面，不写在这里。 */
export const TERMS = {
  疲劳: "英雄用能力、多走路时付的，付的不能超过耐力。被迫承受时，超出的部分改受伤害。休息能消掉。",
  横置: "这张牌用过了。横置的牌不能再横置，不用横置的能力还能用。英雄的牌到他下次激活时恢复，指挥官方的到本轮结束时恢复。",
  耗尽: "用掉以后，这一局都不能再用。",
  传奇: "这名英雄生命 +10，每轮能激活两次。",
  大防御: "防御方掷出它，这次攻击就完全落空。",
  电: "攻击方掷出来以后，花掉它换武器和能力上写的效果。",
  距离: "掷出的距离加起来，不少于和目标隔的格数才打得中。近战不用比。",
} as const;
