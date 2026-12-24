import type { TokenDef } from "../api/types";

/**
 * 没配图的标记按用途画一套通用科幻图标，代替原来的“底色加首字”。
 * 图标是本项目自己画的：24×24 网格、2 像素描边、圆头，只用基本几何形状，不取任何游戏的原图案。
 * 底色照旧是标记自己的颜色（红蓝绿黄、阵营色），图标用压在底色上看得清的深色或浅色。
 * 同一份路径数据给平面视图的 <path> 和 3D 视图的 Path2D 共用，两边长得一样。
 */
export type TokenIconKind =
  | "deploy"
  | "evac"
  | "passage"
  | "explosive"
  | "terminal"
  | "power"
  | "weapon"
  | "data"
  | "crate"
  | "person"
  | "creature"
  | "mission"
  | "device";

export const TOKEN_ICONS: Record<TokenIconKind, string> = {
  // 部署点：往下落进一个框。
  deploy: "M12 3v10 M7.5 8.5 12 13l4.5-4.5 M4 15v5h16v-5",
  // 撤离点：箭头穿出一道门框。
  evac: "M13 3.5H5v17h8 M10 12h11 M17 8l4 4-4 4",
  // 楼梯、隧道：台阶。
  passage: "M3 20h5v-5h5v-5h5V5h3",
  // 炸药、薄弱点、气罐：爆开的尖星。
  explosive: "M12 2.5l1.8 5.2 5-2.3-2.3 5 5.2 1.6-5.2 1.8 2.3 5-5-2.3L12 21.5l-1.8-5.2-5 2.3 2.3-5L2.3 12l5.2-1.8-2.3-5 5 2.3z",
  // 终端、控制台：屏幕加底座，屏上两行。
  terminal: "M3 4h18v12H3z M8 20h8 M12 16v4 M7 8h6 M7 12h4",
  // 电池、发电机：闪电。
  power: "M13.5 2 5 13.5h6L10 22l9-12h-6z",
  // 武器：侧面看的手枪，枪管朝右、握把斜向下。
  weapon: "M3 7.5h16.5v4H13l-1 1.5H9.5L8 19.5H4.5L6 11.5H3z M19.5 9.5H22 M9.5 13l1.5-1.5",
  // 数据、物品、部件：芯片。
  data: "M7 7h10v10H7z M10 3v4 M14 3v4 M10 17v4 M14 17v4 M3 10h4 M3 14h4 M17 10h4 M17 14h4",
  // 物资箱、货物：立体箱子。
  crate: "M12 2.5 20.5 7v10L12 21.5 3.5 17V7z M3.5 7 12 11.5 20.5 7 M12 11.5v10",
  // 人物：头和肩。
  person: "M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z M4.5 21v-1a7.5 7.5 0 0 1 15 0v1",
  // 野兽、坐骑：三道爪痕。
  creature: "M6 3.5c1.5 5 1 10.5-2 16 M12 2.5c1.5 6 1 12.5-2 19 M18 3.5c1.5 5 1 10.5-2 16",
  // 任务标记、目标点：准星。
  mission: "M12 19a7 7 0 1 0 0-14 7 7 0 0 0 0 14z M12 2v4 M12 18v4 M2 12h4 M18 12h4 M13.5 12a1.5 1.5 0 1 1-3 0 1.5 1.5 0 0 1 3 0z",
  // 装置：信标、炮塔、摄像机、机器人这类，画成发信号的天线。
  device: "M12 13v8 M8 21h8 M13.5 11.5a1.5 1.5 0 1 1-3 0 1.5 1.5 0 0 1 3 0z M8.5 8a5 5 0 0 1 7 0 M5.5 5a9 9 0 0 1 13 0",
};

// 按编号和中文名里的词归类，先判断词义窄的类（部署、撤离、楼梯、炸药），再判断宽的（人物、装置）。
const RULES: [TokenIconKind, RegExp][] = [
  ["deploy", /deploy|部署点/],
  ["evac", /evac|exit|撤离|出口/],
  ["passage", /stairs|tunnel|楼梯|隧道/],
  ["explosive", /explosive|weak-point|gas-canister|炸药|薄弱点|气体/],
  ["terminal", /terminal|console|panel|database|security-lock|终端|控制台|面板|数据库/],
  ["power", /power|battery|fuel-cell|generator|电池|发电机|发生器|能量/],
  ["weapon", /weapon|laser|cannon|武器|激光|大炮/],
  ["data", /data|chip|recorder|key-component|artifact|item|document|数据|芯片|记录仪|部件|文物|物品|文件/],
  ["crate", /crate|cargo|chest|salvage|freight|loot|ammo|treasure|cache|contraband|dig-site|物资|货物|藏匿|违禁品|发掘/],
  ["creature", /beast|mount|兽|蛛/],
  ["person", /member|patron|senator|thug|contact|captive|prisoner|ordinary|raider|俘虏|囚犯|难民|顾客|暴徒|突袭者|联络人|议员|帮派/],
  ["mission", /mission|neutral|wave|signal|coordinate|control-point|tactical|targeting|任务|波动|信号|坐标|控制点|战术位置|瞄准/],
  [
    "device",
    /relay|beacon|holocam|resonator|pillar|remote|courier|prototype|droid|infuser|chamber|card-table|poster|bug|slicing|shield|turret|station|中继|信标|摄像|谐振|柱|训练器|机器人|输液|碳冻|牌桌|海报|窃听|护盾|炮塔|安保站/,
  ],
];

/** 没配图的标记归到哪一类；配了图的、门、记疲劳的和认不出的给 null（门画在格边上，其余照旧写首字）。 */
export function tokenIconKind(def: Pick<TokenDef, "id" | "name" | "nameZh" | "image"> | undefined): TokenIconKind | null {
  if (!def || def.image || def.id === "door") return null;
  const text = `${def.id} ${def.name} ${def.nameZh ?? ""}`.toLowerCase();
  // 任务里借来记疲劳的标记，写“疲”比画图标好认。
  if (/strain|疲劳/.test(text)) return null;
  return RULES.find(([, re]) => re.test(text))?.[0] ?? null;
}

/** 压在底色上的图标颜色：底色亮用深色，底色暗用浅色。颜色不是 #rrggbb 时按暗底处理。 */
export function iconInk(color: string) {
  const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(color.trim());
  if (!m) return "rgba(255,255,255,0.92)";
  const [r, g, b] = m.slice(1).map((h) => parseInt(h, 16) / 255);
  const lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
  return lum > 0.45 ? "rgba(10,12,16,0.82)" : "rgba(255,255,255,0.92)";
}
