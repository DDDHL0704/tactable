// 小图标，全部内联 SVG，跟随 currentColor。

type P = { size?: number };
const box = (size = 14) => ({ width: size, height: size, viewBox: "0 0 16 16", fill: "none", "aria-hidden": true });

export const IconHeart = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M8 14s-5.5-3.3-5.5-7.2A3.1 3.1 0 0 1 8 4.6a3.1 3.1 0 0 1 5.5 2.2C13.5 10.7 8 14 8 14Z" fill="currentColor" />
  </svg>
);

export const IconSpeed = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M2 11h6M4 8h7M6 5h7" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" />
  </svg>
);

export const IconStrain = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M9.2 1.5 3.5 9h4.1l-.9 5.5L12.5 7H8.4l.8-5.5Z" fill="currentColor" />
  </svg>
);

/** 威胁：指挥官方部署和增援花的就是它。 */
export const IconThreat = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M8 1.6 13.6 4.8v6.4L8 14.4 2.4 11.2V4.8Z" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" />
    <path d="M8 4.8 11 10H5Z" fill="currentColor" />
  </svg>
);

export const IconLock = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M5.2 7.2V5.4a2.8 2.8 0 0 1 5.6 0v1.8" fill="none" stroke="currentColor" strokeWidth="1.6" />
    <rect x="3.5" y="7" width="9" height="7" rx="1.6" fill="currentColor" />
  </svg>
);

export const IconCheck = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="m3 8.6 3.4 3.4L13 4.8" fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

export const IconRanged = ({ size }: P) => (
  <svg {...box(size)}>
    <circle cx="8" cy="8" r="5" stroke="currentColor" strokeWidth="1.5" />
    <path d="M8 1.5v3M8 11.5v3M1.5 8h3M11.5 8h3" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
    <circle cx="8" cy="8" r="1.3" fill="currentColor" />
  </svg>
);

export const IconMelee = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M3 13 12.5 3.5M10 3h3v3M4.5 9.5l2 2M2.5 13.5l1-1" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

export const IconShield = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M8 1.8 13 3.6v4c0 3.2-2.2 5.4-5 6.6-2.8-1.2-5-3.4-5-6.6v-4L8 1.8Z" fill="currentColor" />
  </svg>
);

export const IconUndo = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M5 4 2 7l3 3" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M2.5 7H10a3.5 3.5 0 0 1 0 7H7" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" />
  </svg>
);

export const IconLayers = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="m8 2 6 3-6 3-6-3 6-3Z" fill="currentColor" />
    <path d="m2 8.5 6 3 6-3M2 11.5l6 3 6-3" stroke="currentColor" strokeWidth="1.4" strokeLinejoin="round" />
  </svg>
);

export const IconShuffle = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M2 4.5h2.5c3.5 0 3.5 7 7 7H14M2 11.5h2.5c1.4 0 2.2-1.1 2.8-2.4M9 6.6c.6-1.1 1.4-2.1 2.5-2.1H14" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
    <path d="m12 2.5 2 2-2 2M12 9.5l2 2-2 2" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

/** 复位视角：一个准星。 */
/** 转动视角的弧形箭头；cw 为顺时针。 */
export const IconTurn = ({ size, cw }: P & { cw?: boolean }) => (
  <svg {...box(size)}>
    <path
      d={cw ? "M3.5 8A4.5 4.5 0 1 1 8 12.5M9.7 10.8 8 12.5l1.7 1.7" : "M12.5 8A4.5 4.5 0 1 0 8 12.5M6.3 10.8 8 12.5l-1.7 1.7"}
      stroke="currentColor"
      strokeWidth="1.5"
      strokeLinecap="round"
      strokeLinejoin="round"
    />
  </svg>
);

export const IconRecenter = ({ size }: P) => (
  <svg {...box(size)}>
    <circle cx="8" cy="8" r="4.2" stroke="currentColor" strokeWidth="1.5" />
    <circle cx="8" cy="8" r="1.4" fill="currentColor" />
    <path d="M8 1.5v2.3M8 12.2v2.3M1.5 8h2.3M12.2 8h2.3" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
  </svg>
);

/** 朝下的尖角，展开时由样式翻过来。 */
export const IconChevron = ({ size }: P) => (
  <svg {...box(size)}>
    <path d="M3.5 6l4.5 4.5L12.5 6" stroke="currentColor" strokeWidth="1.8" fill="none" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

export const IconSound = ({ size, off }: P & { off?: boolean }) => (
  <svg {...box(size)}>
    <path d="M2.5 6v4H5l3.5 3V3L5 6H2.5Z" fill="currentColor" />
    {off ? (
      <path d="m11 6 3.5 4M14.5 6 11 10" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
    ) : (
      <path d="M10.8 6a3 3 0 0 1 0 4M12.7 4.2a5.6 5.6 0 0 1 0 7.6" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
    )}
  </svg>
);
