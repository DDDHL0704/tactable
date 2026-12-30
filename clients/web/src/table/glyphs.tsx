// 骰面和结算标记上的符号：伤害、电、格挡、抗电、大防御、距离。立体骰子的贴图和页面上的圆标记画的是同一套，
// 从骰子飞出来变成标记时认得出是同一个东西。

export type GlyphKind = "damage" | "surge" | "block" | "evade" | "dodge" | "accuracy";

const burst = Array.from({ length: 16 }, (_, i) => {
  const [r, a] = [i % 2 ? 4.6 : 11, (i * Math.PI) / 8 - Math.PI / 2];
  return `${i ? "L" : "M"}${(12 + r * Math.cos(a)).toFixed(2)} ${(12 + r * Math.sin(a)).toFixed(2)}`;
}).join("") + "Z";
const bolt = "M13.8 1 4.6 13.4h5.6L8.2 23 19.4 9.4h-6.2L17 1Z";
const shield = "M12 1.4 21 4.4v7.2c0 5.2-3.6 9-9 11-5.4-2-9-5.8-9-11V4.4Z";
const SLASH = "M3 20 21 4";
const CROSS = "M7.5 7.5l9 8.5M16.5 7.5l-9 8.5";

/** cut 是在实心图形上再划几道：抗电是划掉的电，大防御是打叉的盾。line 的只描边。 */
const GLYPH: Record<GlyphKind, { d: string; cut?: string; line?: boolean }> = {
  damage: { d: burst },
  surge: { d: bolt },
  block: { d: shield },
  evade: { d: bolt, cut: SLASH },
  dodge: { d: shield, cut: CROSS },
  accuracy: { d: "M12 3v5M12 16v5M3 12h5M16 12h5M18.5 12a6.5 6.5 0 1 1-13 0a6.5 6.5 0 1 1 13 0", line: true },
};

export function Glyph({ kind }: { kind: GlyphKind }) {
  const g = GLYPH[kind];
  return (
    <svg className="glyph" viewBox="0 0 24 24" aria-hidden>
      {g.line ? <path d={g.d} fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" /> : <path d={g.d} fill="currentColor" />}
      {g.cut && <path d={g.cut} stroke="var(--cut-line, #20262a)" strokeWidth="4.6" />}
      {g.cut === SLASH && <path d={g.cut} stroke="currentColor" strokeWidth="2" />}
    </svg>
  );
}

/** 画到骰面贴图上，x、y 是中心，size 是边长；paper 是骰子本身的颜色，用来划开实心图形。 */
export function stampGlyph(c: CanvasRenderingContext2D, kind: GlyphKind, x: number, y: number, size: number, ink: string, paper: string) {
  const g = GLYPH[kind];
  const stroke = (d: string, color: string, width: number) => {
    c.strokeStyle = color;
    c.lineWidth = width;
    c.stroke(new Path2D(d));
  };
  c.save();
  c.translate(x - size / 2, y - size / 2);
  c.scale(size / 24, size / 24);
  c.lineCap = "round";
  if (g.line) stroke(g.d, ink, 2.2);
  else {
    c.fillStyle = ink;
    c.fill(new Path2D(g.d));
  }
  if (g.cut) stroke(g.cut, paper, g.cut === SLASH ? 4.6 : 3);
  if (g.cut === SLASH) stroke(g.cut, ink, 2);
  c.restore();
}
