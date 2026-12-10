// 演示用的原创贴图：全部用 SVG 图案画出来，不依赖图片文件。
// 图案都是 48×48（一格），按用户坐标平铺，和格子天然对齐。

const Rivets = ({ color = "#626a76" }: { color?: string }) => (
  <g fill={color} stroke="#1d2026" strokeWidth={0.6}>
    <circle cx={5.5} cy={5.5} r={1.3} />
    <circle cx={42.5} cy={5.5} r={1.3} />
    <circle cx={5.5} cy={42.5} r={1.3} />
    <circle cx={42.5} cy={42.5} r={1.3} />
  </g>
);

/** 一块金属地板：接缝、上沿高光、下沿阴影、四角铆钉。 */
const Plate = ({ fill = "url(#g-plate)" }: { fill?: string }) => (
  <>
    <rect width={48} height={48} fill="#1f2228" />
    <rect x={1} y={1} width={46} height={46} rx={2} fill={fill} />
    <path d="M3 1.8H45" stroke="#fff" strokeOpacity={0.09} />
    <path d="M1.8 3V45" stroke="#fff" strokeOpacity={0.05} />
    <path d="M3 46.2H45" stroke="#000" strokeOpacity={0.4} />
    <path d="M46.2 3V45" stroke="#000" strokeOpacity={0.3} />
  </>
);

export function MapDefs() {
  return (
    <defs>
      <linearGradient id="g-plate" x1="0" y1="0" x2="0.3" y2="1">
        <stop offset="0" stopColor="#4a505b" />
        <stop offset="1" stopColor="#3a3f48" />
      </linearGradient>
      <linearGradient id="g-plate-dirt" x1="0" y1="0" x2="0.3" y2="1">
        <stop offset="0" stopColor="#4a453b" />
        <stop offset="1" stopColor="#38342d" />
      </linearGradient>
      <linearGradient id="g-crate" x1="0" y1="0" x2="0.4" y2="1">
        <stop offset="0" stopColor="#7a6140" />
        <stop offset="1" stopColor="#4f3e28" />
      </linearGradient>
      <radialGradient id="g-pit" cx="0.5" cy="0.45" r="0.65">
        <stop offset="0" stopColor="#000" />
        <stop offset="0.65" stopColor="#07080a" />
        <stop offset="1" stopColor="#25282e" />
      </radialGradient>
      <radialGradient id="g-base-p1" cx="0.38" cy="0.32" r="0.75">
        <stop offset="0" stopColor="#a1463c" />
        <stop offset="0.55" stopColor="#5a221d" />
        <stop offset="1" stopColor="#2b0f0c" />
      </radialGradient>
      <radialGradient id="g-base-p2" cx="0.38" cy="0.32" r="0.75">
        <stop offset="0" stopColor="#4a7fc4" />
        <stop offset="0.55" stopColor="#1f3a63" />
        <stop offset="1" stopColor="#0d1a2e" />
      </radialGradient>
      <radialGradient id="g-base-neutral" cx="0.38" cy="0.32" r="0.75">
        <stop offset="0" stopColor="#85887f" />
        <stop offset="0.55" stopColor="#43453f" />
        <stop offset="1" stopColor="#1d1e1b" />
      </radialGradient>
      <radialGradient id="g-light" cx="0.5" cy="0.45" r="0.75">
        <stop offset="0" stopColor="#c8d6ff" stopOpacity={0.07} />
        <stop offset="0.55" stopColor="#000" stopOpacity={0.05} />
        <stop offset="1" stopColor="#000" stopOpacity={0.38} />
      </radialGradient>
      <clipPath id="clip-disc" clipPathUnits="objectBoundingBox">
        <circle cx="0.5" cy="0.5" r="0.5" />
      </clipPath>

      <pattern id="tx-floor" width="48" height="48" patternUnits="userSpaceOnUse">
        <Plate />
        <path d="M14 31l10-4M27 15l6 3" stroke="#fff" strokeOpacity={0.035} strokeWidth={2} strokeLinecap="round" />
        <Rivets />
      </pattern>

      <pattern id="tx-floor-vent" width="48" height="48" patternUnits="userSpaceOnUse">
        <Plate />
        {[0, 1, 2, 3, 4].map((i) => (
          <g key={i}>
            <rect x={13} y={15 + i * 4} width={22} height={2.2} rx={1.1} fill="#1a1d22" />
            <rect x={13} y={17.2 + i * 4} width={22} height={0.7} fill="#fff" fillOpacity={0.06} />
          </g>
        ))}
        <Rivets />
      </pattern>

      <pattern id="tx-floor-grate" width="48" height="48" patternUnits="userSpaceOnUse">
        <Plate />
        <rect x={9} y={9} width={30} height={30} rx={2} fill="#23272e" stroke="#16181c" />
        {[0, 1, 2, 3, 4, 5].map((i) => (
          <g key={i} stroke="#4b525d" strokeWidth={1.4}>
            <line x1={12 + i * 4.8} y1={11} x2={12 + i * 4.8} y2={37} />
            <line x1={11} y1={12 + i * 4.8} x2={37} y2={12 + i * 4.8} />
          </g>
        ))}
        <Rivets />
      </pattern>

      {/* 困难地形：碎石和残骸铺在脏地板上 */}
      <pattern id="tx-rubble" width="48" height="48" patternUnits="userSpaceOnUse">
        <Plate fill="url(#g-plate-dirt)" />
        <g stroke="#1e1b16" strokeWidth={0.8} strokeLinejoin="round">
          <polygon points="7,11 14,7 18,12 12,17" fill="#6a6152" />
          <polygon points="27,6 35,9 33,15 26,13" fill="#5a5245" />
          <polygon points="31,24 40,22 42,30 34,33" fill="#6e6656" />
          <polygon points="9,29 17,26 20,33 13,37 8,35" fill="#5f5749" />
          <polygon points="21,38 28,36 30,42 23,43" fill="#544d41" />
          <polygon points="19,18 24,17 25,22 20,23" fill="#7a705e" />
        </g>
        <g fill="#fff" fillOpacity={0.09}>
          <polygon points="8,11 14,8 15,10 10,12" />
          <polygon points="32,24 39,23 39,25 33,26" />
          <polygon points="10,29 16,27 17,29 11,31" />
        </g>
        <g fill="#2a2620">
          <circle cx={39} cy={40} r={1.6} />
          <circle cx={25} cy={28} r={1.2} />
          <circle cx={6} cy={22} r={1.3} />
          <circle cx={42} cy={13} r={1.1} />
        </g>
        <path d="M2 46 L10 38" stroke="#e8b14a" strokeOpacity={0.35} strokeWidth={2.5} />
      </pattern>

      {/* 阻挡地形：货箱 */}
      <pattern id="tx-crate" width="48" height="48" patternUnits="userSpaceOnUse">
        <rect width={48} height={48} fill="#15120d" />
        <rect x={2} y={2} width={44} height={44} rx={2.5} fill="url(#g-crate)" />
        <rect x={5.5} y={5.5} width={37} height={37} fill="none" stroke="#3b2d1b" strokeWidth={2.2} />
        <path d="M8 8L40 40M40 8L8 40" stroke="#3b2d1b" strokeWidth={3.2} strokeLinecap="round" />
        <path d="M8 9.5L38.5 40M39 8.6 9.2 38.4" stroke="#fff" strokeOpacity={0.07} strokeWidth={1} />
        <path d="M3.5 3.2H44.5" stroke="#fff" strokeOpacity={0.18} />
        <path d="M3.5 44.8H44.5" stroke="#000" strokeOpacity={0.45} strokeWidth={1.5} />
        <g fill="#2a2015">
          <circle cx={5.5} cy={5.5} r={1.2} />
          <circle cx={42.5} cy={5.5} r={1.2} />
          <circle cx={5.5} cy={42.5} r={1.2} />
          <circle cx={42.5} cy={42.5} r={1.2} />
        </g>
      </pattern>

      {/* 不可通行：深坑，边缘一圈警示虚线 */}
      <pattern id="tx-pit" width="48" height="48" patternUnits="userSpaceOnUse">
        <rect width={48} height={48} fill="#1f2228" />
        <rect x={1} y={1} width={46} height={46} rx={2} fill="url(#g-pit)" />
        <rect x={3} y={3} width={42} height={42} rx={2} fill="none" stroke="#e8b14a" strokeOpacity={0.4} strokeDasharray="5 4" />
      </pattern>

      {/* 阻挡边：黄黑警示条 */}
      <pattern id="hazard" width="10" height="10" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
        <rect width={10} height={10} fill="#d9a43c" />
        <rect width={5} height={10} fill="#1b1b1b" />
      </pattern>

      <pattern id="mark-hatch" width="8" height="8" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
        <line x1="0" y1="0" x2="0" y2="8" stroke="#e8b14a" strokeOpacity={0.55} strokeWidth={2.5} />
      </pattern>
    </defs>
  );
}
