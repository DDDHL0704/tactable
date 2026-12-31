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

-- 开房时的内容包单独保存，桌面操作只更新 rooms.snapshot。
CREATE TABLE IF NOT EXISTS room_packages (
    room_id TEXT PRIMARY KEY REFERENCES rooms(id),
    document TEXT NOT NULL
);

-- 把旧的活跃房间从内嵌快照升级，整个迁移可重复执行。
BEGIN;
INSERT INTO room_packages (room_id, document)
SELECT id, json_extract(snapshot, '$.package') FROM rooms
WHERE archived = 0 AND NOT EXISTS (SELECT 1 FROM room_packages WHERE room_id = rooms.id);
UPDATE rooms SET snapshot = json_remove(snapshot, '$.package')
WHERE archived = 0 AND json_type(snapshot, '$.package') = 'object';
COMMIT;

-- SQLite 桌面操作明细，可重复建表。整段撤销只写一行，从 undone_seq 往回到 undone_to_seq（含）。
-- 单步撤销和直接换人只填 undone_seq。旧库由 Database 启动时检查并补列，不改旧行。
CREATE TABLE IF NOT EXISTS room_operations (
    room_id TEXT NOT NULL REFERENCES rooms(id),
    seq INTEGER NOT NULL,
    at TEXT NOT NULL,
    seat TEXT NOT NULL,
    type TEXT NOT NULL,
    text TEXT NOT NULL,
    undone_seq INTEGER,
    undone_to_seq INTEGER,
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

-- 大厅列表、认座位和查版本号要用的几项，保存存档时一起写。可以重复执行。
-- 缺行或 updated_at 和存档对不上时，服务器读到就按存档重算。以后改了 document 里的项，清空这张表即可。
CREATE TABLE IF NOT EXISTS campaign_index (
    id TEXT PRIMARY KEY REFERENCES campaigns(id) ON DELETE CASCADE,
    updated_at TEXT NOT NULL,
    document TEXT NOT NULL
);

-- SQLite 故事书战役每席一条恢复码。可单独重复执行，老存档由服务启动时补齐。
CREATE TABLE IF NOT EXISTS campaign_recovery (
    campaign_id TEXT NOT NULL REFERENCES campaigns(id) ON DELETE CASCADE,
    seat TEXT NOT NULL CHECK (seat IN ('p1', 'p2')),
    code TEXT NOT NULL UNIQUE CHECK (length(code) = 8 AND code NOT GLOB '*[^23456789ABCDEFGHJKMNPQRSTUVWXYZ]*'),
    PRIMARY KEY (campaign_id, seat)
);

-- 玩家保存的开局方案。可以重复执行。
CREATE TABLE IF NOT EXISTS plans (
    id TEXT PRIMARY KEY,
    player_id TEXT NOT NULL,
    package_id TEXT NOT NULL,
    document TEXT NOT NULL
);
