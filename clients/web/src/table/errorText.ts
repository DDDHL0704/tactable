import { NOT_SENT } from "../api/resend";

/** 服务器因为有待选而没收的操作。 */
const CHOICE_PENDING = "choicePending";

/**
 * 出错条上写什么。这两种原因会自己过去，所以按现在的连接和待选来写，不留着过时的话：
 * 连上了就说已恢复；等对方选时不提撤销，对方选完就收起。choice 是现在的待选：谁在选，自己选时是 "me"，没有是 null。
 */
export function errorText(failed: { text: string; code?: string } | null, online: boolean, choice: string | null): string | null {
  if (failed?.code === NOT_SENT && online) return "连接已恢复，上一步没有发出";
  if (failed?.code === CHOICE_PENDING && choice !== "me") return choice && `等${choice}选完再操作`;
  return failed?.text ?? null;
}
