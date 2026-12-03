/// <reference types="@cloudflare/vitest-pool-workers/types" />
import { env, runInDurableObject, SELF } from "cloudflare:test";
import { beforeEach, describe, expect, it } from "vitest";
import type { Env } from "../src/index";
import type { ShopDO } from "../src/shop";

const E = env as unknown as Env;

const BASE = "https://w.example/v1";

async function call(method: string, path: string, body?: unknown, token?: string, extraHeaders: Record<string, string> = {}) {
  const headers: Record<string, string> = { ...extraHeaders };
  if (token) headers["Authorization"] = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const res = await SELF.fetch(BASE + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await res.text();
  let data: any = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  return { status: res.status, data };
}

const parcel = (id: string, over: Record<string, unknown> = {}) => ({
  id, orderId: "O-" + id, track: "TRK-" + id, platform: "Shopee", orderType: "Trả hàng", status: "Chưa trả", price: 100000,
  items: [{ product: "Áo thun", color: "Đen", size: "M", qty: 1, returnedQty: 0 }], ...over,
});

let owner: string, phoneA: string, phoneB: string, pc: string;

async function pair(ownerToken: string, name: string, kind: "phone" | "pc"): Promise<string> {
  const start = await call("POST", "/pair/start", {}, ownerToken);
  expect(start.status).toBe(200);
  const done = await call("POST", "/pair/complete", { code: start.data.code, deviceName: name, kind });
  expect(done.status).toBe(200);
  return done.data.token as string;
}

async function importParcels(parcels: unknown[], key = "test-import-key") {
  return call("POST", "/import", { source: "sheet", signature: "sig1", parcels }, undefined, { "X-Import-Key": key });
}

const scan = (token: string, code: string, opId = crypto.randomUUID()) =>
  call("POST", "/ops", { ops: [{ opId, type: "scan", code }] }, token).then((r) => ({ ...r, res: r.data?.results?.[0] }));

async function stub() {
  return E.SHOP.get(E.SHOP.idFromName("main"));
}

const TABLES = ["import_issues", "import_log", "ai_digest", "return_watch", "devices","pair_codes", "parcels", "parcel_codes", "ops_done", "audit_log", "scans", "photos", "import_state", "quota"];

// Trạng thái Durable Object được giữ giữa các test: xóa sạch bảng + ảnh trước mỗi test rồi tạo lại thiết bị.
beforeEach(async () => {
  const s = await stub();
  await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
    for (const t of TABLES) state.storage.sql.exec(`DELETE FROM ${t}`);
    state.storage.sql.exec("UPDATE meta SET v = '0' WHERE k = 'rev'");
    state.storage.sql.exec("DELETE FROM meta WHERE k <> 'rev'");
  });
  const listed = await E.IMAGES.list();
  if (listed.objects.length) await E.IMAGES.delete(listed.objects.map((o: { key: string }) => o.key));
  const b = await call("POST", "/pair/bootstrap", { bootstrapKey: "test-bootstrap-key", deviceName: "Máy chủ", kind: "pc" });
  expect(b.status).toBe(200);
  owner = b.data.token;
  phoneA = await pair(owner, "Điện thoại A", "phone");
  phoneB = await pair(owner, "Điện thoại B", "phone");
  pc = await pair(owner, "Máy tính 1", "pc");
});

describe("quét kiện đang ở Kho lưu trữ (ảnh 44-45, 03/12/2026)", () => {
  const get = async (id: string) => (await call("GET", "/sync?since=0", undefined, owner)).data.changes.map((c: any) => c.parcel).filter((p: any) => p?.id === id).at(-1);
  const received = { status: "Hàng đã trả", recvDate: "01/12/2026 16:36:01" };

  it("đã nhận rồi vào lưu trữ: báo trùng kèm kiện, không sửa gì", async () => {
    await importParcels([parcel("arc1", { ...received, isArchived: true, archivedAt: "02/12/2026 17:00:00" })]);
    const before = await get("arc1");
    const r = await scan(phoneA, "TRK-arc1");
    expect(r.res.result).toMatchObject({ outcome: "alreadyReceived", ack: true, receivedAt: received.recvDate });
    expect(r.res.result.parcel.items).toHaveLength(1);
    expect(await get("arc1")).toEqual(before);
  });

  it("chưa nhận mà ở lưu trữ: KHÔNG tự nhận, yêu cầu kiểm tra", async () => {
    await importParcels([parcel("arc2", { isArchived: true })]);
    const r = await scan(phoneA, "TRK-arc2");
    expect(r.res.result).toMatchObject({ outcome: "needsManualCheck", ack: false });
    expect((await get("arc2")).status).toBe("Chưa trả");
  });

  it("đã xóa vẫn báo không tìm thấy", async () => {
    await importParcels([parcel("arc3", { ...received })]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "delete", id: "arc3" }] }, owner);
    expect((await scan(phoneA, "TRK-arc3")).res.result.outcome).toBe("notFound");
  });

  it("mã riêng của kiện lưu trữ không được nhận nhầm kiện khác cùng mã giao đi", async () => {
    await importParcels([
      parcel("kA", { ...received, isArchived: true, track: "TRK-KA" }),
      parcel("kB", { track: "TRK-KB", forwardTrack: "TRK-KA" }),
    ]);
    const r = await scan(phoneA, "TRK-KA");
    expect(r.res.result).toMatchObject({ outcome: "alreadyReceived", parcel: { id: "kA" } });
    expect((await get("kB")).status).toBe("Chưa trả");
  });

  it("nhiều kiện lưu trữ cùng mã giao đi: mơ hồ", async () => {
    await importParcels([
      parcel("m1", { ...received, isArchived: true, forwardTrack: "FW-CHUNG" }),
      parcel("m2", { ...received, isArchived: true, forwardTrack: "FW-CHUNG" }),
    ]);
    expect((await scan(phoneA, "FW-CHUNG")).res.result.outcome).toBe("ambiguous");
  });
});
