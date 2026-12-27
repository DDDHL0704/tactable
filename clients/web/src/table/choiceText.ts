// 花涌动这类待选的按钮上写什么。

/**
 * 带估算的选项拆成两截：前面是花费，后面是得到什么。触屏第一下只摆出估算（armed），前面那截换成“再点确认”。
 * 两截分开画，前面那截宽度固定，换字时按钮不变宽，第二下还点在原处。
 */
export function optionParts(label: string, armed: boolean): [lead: string, gain: string] {
  const [, lead = "", gain = label] = /^(花 \d+ 点：)([\s\S]+)$/.exec(label) ?? [];
  return [armed ? "再点确认" : lead, gain];
}

/** “结束花费”时手里还有没花的涌动，就写明会放弃几点；剩几点服务器写在待选的提示里。 */
export function optionLabel(label: string, prompt: string | null | undefined): string {
  const left = label === "结束花费" ? Number(/^剩余 (\d+) 点涌动/.exec(prompt ?? "")?.[1] ?? 0) : 0;
  return left > 0 ? `放弃剩余 ${left} 点` : label;
}
