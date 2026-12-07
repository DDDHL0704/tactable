-- 初始化本地库，可以重复执行。内容包以整份 JSON 保存。
CREATE TABLE IF NOT EXISTS packages (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    version INTEGER NOT NULL,
    document TEXT NOT NULL
);

-- 房间快照和归档标记。归档房间保留在库里。
CREATE TABLE IF NOT EXISTS rooms (
    id TEXT PRIMARY KEY,
    code TEXT NOT NULL UNIQUE,
    archived INTEGER NOT NULL DEFAULT 0,
    snapshot TEXT NOT NULL
);
