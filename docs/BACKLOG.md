# 待办

勾掉表示已合入 main。新发现的问题追加到对应一节末尾。

## M1 后端：服务骨架和桌面状态（TA 线）

- [x] TA-1 解决方案骨架：`Tactable.slnx`、`src/Tactable.Server`、`tests/Tactable.Server.Tests`、`/api/health`、GitHub Actions（后端构建加测试）、`.editorconfig`
- [x] TA-2 内容包：模型、演示内容包 `samples/demo/`（原创占位内容）、`/api/packages` 读写、资源上传和读取、zip 导入
- [x] TA-3 房间和座位：建房、列表、归档、`JoinRoom`、`TakeSeat`、`LeaveSeat`、断线重连、按座位过滤的 `TableView` 推送、SQLite 持久化（重启不丢）
- [x] TA-4 操作：契约第 7 节除掷骰外的全部操作、中文日志、撤销（至少 50 步）
- [x] TA-5 掷骰：服务器随机数、`dice.roll`、`attack.roll`、重掷、加减骰、修正、`attack.apply`、攻击汇总
- [ ] TA-6 模式预设和 `round.end`
- [ ] TA-7 接入 TB 的几何库：`QueryReach`、`QueryMeasure`，`attack.roll` 附带测量结果
- [ ] TA-8 端到端冒烟：两个 SignalR 客户端从建房打到一方 40 分的脚本化测试

## M1 后端：几何辅助（TB 线）

- [x] TB-1 `docs/geometry.md`：移动、数格、相邻、视线的精确定义（参照参考规则，写明出处页码；有歧义的列为开关并写默认值）
- [x] TB-2 几何库 `src/Tactable.Geometry` 和用例 `tests/Tactable.Geometry.Tests`：移动可达和花费、数格、相邻、视线（返回两条视线）
- [x] TB-3 用例覆盖：墙、门开关、阻挡边、阻挡格、地图外、困难地形、敌我棋子、墙交汇的角、斜走切角、大型棋子测量；每条规则至少一个正例一个反例

## M1 前端（Claude）

- [x] W-1 前端骨架：Vite + React + TS、SignalR 连接、大厅（建房、列表、加入、选座）
- [x] W-2 桌面：地图渲染（地形、墙、门、背景图）、平移缩放、棋子和标记物
- [ ] W-3 部署组面板、单位卡查看、伤害和状态标记操作、激活标记
- [ ] W-4 移动辅助和测量工具（可达格高亮、距离、视线画线）
- [ ] W-5 掷骰面板：自由掷骰、攻击掷骰、重掷、涌动花费按钮、修正、结算
- [ ] W-6 卡区：手牌、牌库、弃牌堆、场上；组卡组
- [ ] W-7 计数器、回合结束、先手、日志、撤销、标点、聊天
- [ ] W-8 接上后端后逐项联调（等 TA-3、TA-4 合入）；本地样例 `#/fixture` 只模拟少数操作

## M2

- [ ] 战役存档层（后端）
- [ ] 地图编辑器、单位卡和卡牌录入、场景编辑（前端）
- [ ] 军队和卡组方案保存、一键载入
