-- 初始化本地库，可以重复执行。内容包以整份 JSON 保存。
CREATE TABLE IF NOT EXISTS packages (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    version INTEGER NOT NULL,
    document TEXT NOT NULL
);
