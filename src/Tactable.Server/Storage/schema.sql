-- 大房间每步都更新快照。WAL 省去把旧页写入回滚日志的开销。
PRAGMA journal_mode = WAL;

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

-- 桌面操作明细。撤销也占一条，undone_seq 指向被撤销的操作。
CREATE TABLE IF NOT EXISTS room_operations (
    room_id TEXT NOT NULL REFERENCES rooms(id),
    seq INTEGER NOT NULL,
    at TEXT NOT NULL,
    seat TEXT NOT NULL,
    type TEXT NOT NULL,
    text TEXT NOT NULL,
    undone_seq INTEGER,
    PRIMARY KEY (room_id, seq)
);

-- 剧本动作在原操作下按位置保存，开局布置使用 seq 0。可以重复执行。
CREATE TABLE IF NOT EXISTS room_story_actions (
    room_id TEXT NOT NULL REFERENCES rooms(id),
    seq INTEGER NOT NULL,
    position INTEGER NOT NULL,
    type TEXT NOT NULL,
    text TEXT NOT NULL,
    audience TEXT,
    PRIMARY KEY (room_id, seq, position)
);

-- 战役资料和任务历史随存档一起保存。可以重复执行，旧房间无需迁移。
CREATE TABLE IF NOT EXISTS campaigns (
    id TEXT PRIMARY KEY,
    updated_at TEXT NOT NULL,
    document TEXT NOT NULL
);

-- 玩家保存的开局方案。可以重复执行。
CREATE TABLE IF NOT EXISTS plans (
    id TEXT PRIMARY KEY,
    player_id TEXT NOT NULL,
    package_id TEXT NOT NULL,
    document TEXT NOT NULL
);
