// 没有账号：浏览器本地生成 playerId，加一个昵称。localStorage 可能不可用（隐私模式），
// 不可用时退回内存里的值，只是刷新后要重新选座。

import { newId } from "./ids";

const KEY = "tactable.identity";
let memory: { playerId: string; nickname: string } | null = null;

export function getIdentity(): { playerId: string; nickname: string } {
  if (memory) return memory;
  try {
    const raw = localStorage.getItem(KEY);
    if (raw) {
      memory = JSON.parse(raw);
      if (memory?.playerId) return memory;
    }
  } catch {
    // 读不到就重新生成
  }
  memory = { playerId: newId(), nickname: "" };
  save();
  return memory;
}

export function setNickname(nickname: string) {
  getIdentity();
  memory = { ...memory!, nickname };
  save();
}

function save() {
  try {
    localStorage.setItem(KEY, JSON.stringify(memory));
  } catch {
    // 存不了不影响本次使用
  }
}
