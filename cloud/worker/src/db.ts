/** Bọc SQLite của Durable Object: đếm số hàng đọc/ghi thật (SqlStorageCursor) để hiển thị hạn mức. */
export type Row = Record<string, SqlStorageValue>;

const PACKED = {
  stock_skus: "SELECT main, sub, color, size, name FROM stock_skus",
  stock_aliases: "SELECT key, sub FROM stock_aliases",
  stock_shelves: "SELECT code, sub FROM stock_shelves",
};
export type PackedTable = keyof typeof PACKED;

export class Db {
  rowsRead = 0;
  rowsWritten = 0;
  constructor(private readonly sql: SqlStorage) {}

  all<T extends Row = Row>(query: string, ...bind: SqlStorageValue[]): T[] {
    const cur = this.sql.exec<T>(query, ...bind);
    const rows = cur.toArray();
    this.rowsRead += cur.rowsRead;
    this.rowsWritten += cur.rowsWritten;
    return rows;
  }

  /**
   * Cả một bảng nhỏ, hay đọc, ít đổi (bảng mã, kệ): gộp thành MỘT dòng trong meta nên mỗi lần chỉ tốn 1 lượt đọc (31/12/2026: hỏi kệ sau mỗi lượt quét tốn 2.336).
   * Bản gộp nằm cùng giao dịch với dữ liệu và tự bỏ khi bảng bị ghi (xem `run`), nên không bao giờ cũ, kể cả khi giao dịch bị hủy.
   */
  table(name: PackedTable): Row[] {
    const kept = this.first<Row>("SELECT v FROM meta WHERE k = ?", "cache:" + name);
    if (kept) return JSON.parse(kept.v as string) as Row[];
    const rows = this.all<Row>(PACKED[name]);
    const v = JSON.stringify(rows);
    if (v.length < 600_000) this.run("INSERT OR REPLACE INTO meta(k, v) VALUES (?, ?)", "cache:" + name, v);   // một ô tối đa 2 MB
    return rows;
  }

  first<T extends Row = Row>(query: string, ...bind: SqlStorageValue[]): T | undefined {
    return this.all<T>(query, ...bind)[0];
  }

  run(query: string, ...bind: SqlStorageValue[]): number {
    const cur = this.sql.exec(query, ...bind);
    cur.toArray();
    this.rowsRead += cur.rowsRead;
    this.rowsWritten += cur.rowsWritten;
    const written = cur.rowsWritten;
    const target = /^\s*(?:INSERT(?:\s+OR\s+\w+)?\s+INTO|REPLACE\s+INTO|UPDATE|DELETE\s+FROM)\s+(\w+)/i.exec(query)?.[1];
    if (written > 0 && target && target in PACKED) this.run("DELETE FROM meta WHERE k = ?", "cache:" + target);
    return written;
  }

  /** Thực thi nhiều câu lệnh (khởi tạo lược đồ), không tính vào số liệu. */
  exec(script: string): void {
    this.sql.exec(script);
  }
}

export const SCHEMA = `
CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS devices (
  device_id TEXT PRIMARY KEY, name TEXT NOT NULL, kind TEXT NOT NULL, role TEXT NOT NULL,
  token_hash TEXT NOT NULL UNIQUE, created_at INTEGER NOT NULL, last_seen_at INTEGER NOT NULL, revoked INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS pair_codes (code TEXT PRIMARY KEY, expires_at INTEGER NOT NULL, created_by TEXT NOT NULL, used INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS parcels (
  id TEXT PRIMARY KEY, rev INTEGER NOT NULL, updated_at INTEGER NOT NULL, data TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT '', is_archived INTEGER NOT NULL DEFAULT 0, is_deleted INTEGER NOT NULL DEFAULT 0, src_hash TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS parcels_rev ON parcels(rev);
CREATE TABLE IF NOT EXISTS parcel_codes (code TEXT NOT NULL, kind TEXT NOT NULL, parcel_id TEXT NOT NULL, PRIMARY KEY (code, kind, parcel_id)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS parcel_codes_parcel ON parcel_codes(parcel_id);
CREATE TABLE IF NOT EXISTS return_watch (parcel_id TEXT PRIMARY KEY, since INTEGER NOT NULL, off INTEGER NOT NULL DEFAULT 0, rev INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS return_watch_rev ON return_watch(rev);
CREATE TABLE IF NOT EXISTS ops_done (op_id TEXT PRIMARY KEY, result TEXT NOT NULL, at INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS audit_log (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, device_id TEXT NOT NULL, action TEXT NOT NULL, parcel_id TEXT NOT NULL, before TEXT NOT NULL, after TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS audit_parcel ON audit_log(parcel_id, action);
CREATE TABLE IF NOT EXISTS scans (id INTEGER PRIMARY KEY AUTOINCREMENT, parcel_id TEXT NOT NULL, device_id TEXT NOT NULL, at INTEGER NOT NULL, outcome TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS scans_parcel ON scans(parcel_id, device_id, at);
CREATE TABLE IF NOT EXISTS photos (
  photo_id TEXT PRIMARY KEY, parcel_id TEXT NOT NULL, device_id TEXT NOT NULL, mime TEXT NOT NULL,
  size INTEGER NOT NULL, thumb_size INTEGER NOT NULL DEFAULT 0, taken_at INTEGER NOT NULL, deleted_at INTEGER NOT NULL DEFAULT 0,
  keep INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS photos_parcel ON photos(parcel_id);
CREATE INDEX IF NOT EXISTS photos_taken ON photos(taken_at);
CREATE TABLE IF NOT EXISTS import_state (source TEXT PRIMARY KEY, signature TEXT NOT NULL, last_run_at INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS ai_digest (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, slot TEXT NOT NULL, text TEXT NOT NULL, by_ai INTEGER NOT NULL, stats TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS import_log (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, source TEXT NOT NULL, sent INTEGER NOT NULL, added INTEGER NOT NULL, updated INTEGER NOT NULL, skipped INTEGER NOT NULL, ambiguous INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS import_issues (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, source TEXT NOT NULL, data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS stock_skus (sub TEXT PRIMARY KEY, main TEXT NOT NULL, color TEXT NOT NULL, size TEXT NOT NULL, name TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS stock_map (variant_id TEXT PRIMARY KEY, sub TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS stock_moves (id INTEGER PRIMARY KEY AUTOINCREMENT, doc TEXT NOT NULL, kind TEXT NOT NULL, sub TEXT NOT NULL, good INTEGER NOT NULL, damaged INTEGER NOT NULL, place TEXT NOT NULL, ref TEXT NOT NULL, at INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS stock_moves_sub ON stock_moves(sub);
CREATE INDEX IF NOT EXISTS stock_moves_doc ON stock_moves(doc);
CREATE TABLE IF NOT EXISTS stock_docs (seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL UNIQUE, kind TEXT NOT NULL, at INTEGER NOT NULL, note TEXT NOT NULL, who TEXT NOT NULL, extra TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS stock_docs_other ON stock_docs(seq) WHERE kind NOT IN ('return','repaired','undo-return');
CREATE TABLE IF NOT EXISTS stock_sales (order_id TEXT NOT NULL, variant_id TEXT NOT NULL, qty INTEGER NOT NULL, status TEXT NOT NULL, booked INTEGER NOT NULL, PRIMARY KEY (order_id, variant_id)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS stock_shelves (code TEXT PRIMARY KEY, sub TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS stock_bags (no INTEGER PRIMARY KEY, location TEXT NOT NULL, at INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS stock_returns (parcel_id TEXT NOT NULL, sub TEXT NOT NULL, qty INTEGER NOT NULL, outcome INTEGER NOT NULL, at INTEGER NOT NULL, PRIMARY KEY (parcel_id, sub)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS stock_returns_at ON stock_returns(at);
CREATE TABLE IF NOT EXISTS stock_aliases (key TEXT PRIMARY KEY, sub TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS quota (day TEXT PRIMARY KEY, requests INTEGER NOT NULL DEFAULT 0, rows_written INTEGER NOT NULL DEFAULT 0, rows_read INTEGER NOT NULL DEFAULT 0);
`;
