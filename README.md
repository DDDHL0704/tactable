# tactable

两个人远程玩方格战术桌游的网页平台。服务端自动结算攻击、移动和能力效果，玩家选择目标、路径和可选能力。手动修正只用于补救，须填写理由。

- 需求：[docs/REQUIREMENTS.md](docs/REQUIREMENTS.md)
- 前后端接口：[docs/CONTRACT.md](docs/CONTRACT.md)
- 任务清单：[docs/BACKLOG.md](docs/BACKLOG.md)
- 开发指南：[AGENTS.md](AGENTS.md)

目录：

- `src/`、`tests/`：后端（.NET 10、SignalR、SQLite）
- `clients/web/`：前端（React、Vite、TypeScript）
- `samples/demo/`：原创的演示内容包
- `data/`：运行时数据，不进 git
