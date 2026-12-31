# HỢP ĐỒNG API CLOUD (v1) — nguồn chuẩn cho Worker, máy tính, iPhone, Apps Script, công cụ nhập

Trạng thái: **bản đề xuất đã duyệt về hướng** (xem docs/cloud-design.md). Mọi bên viết theo hợp đồng này; muốn đổi phải sửa file này trước.
Dữ liệu trong ví dụ là GIẢ. Mọi thời gian dạng chuỗi giữ **định dạng app cũ** (`dd/MM/yyyy HH:mm[:ss]`) giống `Order` của v2; riêng trường `*At`/`updatedAt` của máy chủ là mili-giây UTC (số nguyên).

## 0. Quy ước chung
- Gốc: `https://<tên-worker>.<tài-khoản>.workers.dev/v1`. JSON UTF-8. Mọi lỗi: `{"error":{"code":"...","message":"tiếng Việt cho người dùng"}}`.
- Mã lỗi HTTP: `401 unauthorized` (token sai/bị thu hồi), `403 forbidden` (không đủ quyền), `404 not_found`, `409 conflict`, `422 invalid`, `429 quota_exceeded` (hết hạn mức ngày → khóa ghi tới hôm sau), `503 unavailable`.
- Header: `Authorization: Bearer <token thiết bị>`; tuỳ chọn `X-Client: pc/1.0` | `ios/1.0` để chẩn đoán.
- **Mất mạng = khóa ghi** (docs/cloud-design.md mục 2): máy khách không được gửi thao tác ghi khi không chắc có mạng; không có hàng đợi ngoại tuyến. Gửi lặp cùng `opId` là an toàn (idempotent).
- Một cửa hàng duy nhất: không có `shopId` trong API.

## 1. Kiểu dữ liệu: Parcel (kiện, "slim")
Một kiện = một `Order` của v2, **bỏ** dữ liệu thô và dữ liệu người mua. Trường (JSON camelCase):

| Trường | Kiểu | Ghi chú |
|---|---|---|
| `id` | string | khóa nội bộ ổn định (v2 `Order.Id`) — **khóa chính** |
| `orderId`, `returnOrderId` | string | mã đơn gốc, mã yêu cầu hoàn |
| `track`, `returnTrack`, `altTrack`, `forwardTrack` | string | mã vận đơn |
| `trackingCodes`, `scanAliases` | string[] | mã thay thế liên kết tường minh |
| `platform`, `orderType`, `platformStatus`, `preOrder`, `status`, `carrier` | string | `status` ∈ `Hàng đã trả`/`Chưa trả`/`Không cần nhận`/`Bị mất`/`Chưa về` |
| `shipDate`, `returnDate`, `recvDate`, `returnedAt`, `deadline` | string | chuỗi định dạng cũ |
| `price` | number | đồng |
| `note` | string | lý do hoàn/hủy |
| `userNote` | string | ghi chú của chủ shop |
| `importWeek`, `importedAt` | string | |
| `isWatchlist`, `watchlistReason`, `isPartialReturn` | bool/string/bool | |
| `photoId` | string | ảnh mới nhất của kiện (xem mục 6) |
| `items` | Item[] | `{product,color,size,qty,returnedQty,sku?,skuId?}` (không gồm `importPrices`) |
| `extra` | object | CHỈ các khóa trong danh sách trắng: `returnReason`, `returnStatus`, `returnShippingStatus`, `returnSuccessTime`, `cancelType`, `forwardCarrier`, `returnCarrier`, `priceNeedsReview`, `priceHasValue` |
| `isArchived`, `archivedAt`, `isDeleted`, `deletedAt`, `deletedFrom` | bool/string | |

**KHÔNG BAO GIỜ gửi:** `buyerNote`, `rawDetails` (địa chỉ giao, tên đăng nhập người mua, phương thức thanh toán, mã khiếu nại, ...), `raw_json`, `photoHistory`, `priceModes`/`importModeSlots`, tên/SĐT/địa chỉ người nhận. Máy chủ **từ chối (422)** khi thấy các khóa này.
Trên máy chủ mỗi kiện có thêm: `rev` (số nguyên tăng dần theo mỗi thay đổi), `updatedAt`, `hash` (băm nội dung để bỏ qua kiện không đổi).

## 2. Ghép thiết bị và quyền
Vai trò: `owner` (chủ) | `staff` (nhân viên). Điện thoại là ứng dụng đầy đủ nên cả hai vai trò dùng được mọi chức năng xem/quét; chỉ `owner` được quản lý thiết bị, thu hồi, xem hạn mức chi tiết, nhập dữ liệu hàng loạt.
- `POST /pair/start` (owner) → `{ "code": "483920", "expiresAt": 1764000000000 }` — mã 6 số, sống 10 phút, dùng một lần.
- `POST /pair/complete` (không cần token) `{ "code": "483920", "deviceName": "Điện thoại kho 1", "kind": "phone"|"pc" }` → `{ "deviceId": "...", "token": "...", "role": "staff" }`. Token chỉ trả MỘT lần; máy chủ lưu băm.
- `POST /pair/join` (không cần token) `{ "joinKey": "...", "deviceName": "iPhone kho 1", "kind": "phone"|"pc" }` → giống `/pair/complete` (vai trò `staff`, token riêng mỗi máy). **Mật khẩu cửa hàng** do chủ tự đặt (`wrangler secret put JOIN_KEY`, ≥ 8 ký tự; không đặt = tắt, trả `503`). Sai → `401`; 10 lần sai / 15 phút → `429` khóa tạm. Không bao giờ đặt mật khẩu vào tệp cài (IPA công khai). Quyết định chủ dự án 26/11/2026: điện thoại tự ghép không cần máy tính.
- Thiết bị đầu tiên (chủ) được tạo bằng **khóa khởi tạo** do chủ đặt trong Worker secrets (`BOOTSTRAP_KEY`): `POST /pair/bootstrap {bootstrapKey, deviceName, kind}` → role `owner`; chỉ dùng được khi chưa có thiết bị nào.
- `GET /devices` (owner) → `[{deviceId, deviceName, kind, role, lastSeenAt, revoked}]`; `DELETE /devices/{deviceId}` (owner) thu hồi.
- `GET /me` → `{deviceId, deviceName, role}` (kiểm tra token còn dùng được).

## 3. Đồng bộ phần thay đổi
`GET /sync?since=<rev>&limit=500` → 
```json
{ "rev": 1234, "more": false, "changes": [
  { "type": "parcel", "rev": 1201, "parcel": { "...Parcel + rev/updatedAt..." } },
  { "type": "returnWatch", "rev": 1210, "key": "<id kiện>", "since": 1764000000000, "off": false }
] }
```
- **Bảng Hàng Hoàn Về** (`type: "returnWatch"`): chỉ đồng bộ phần TƯ CÁCH THÀNH VIÊN (`since` = giờ vào bảng, ms; `off` = đã bị người dùng bỏ khỏi bảng). Chặng 1-4 do máy khách tự tính từ dữ liệu kiện (đã nhận 4; có giờ hàng về 3; "đang về"/có mã vận đơn hoàn 2; còn lại 1). Đơn "Đã đồng ý" (TikTok: chờ khách gửi/đang về) chưa nhận, ở bảng chính tự vào bảng một lần khi máy chủ ghi/nhập kiện; vào rồi thì ở lại, chỉ `rwRemove`/`rwRestore` mới đổi.
- `since=0` lấy toàn bộ. `more=true` thì gọi tiếp với `since` = `rev` lớn nhất vừa nhận.
- Kiện bị xóa/lưu trữ KHÔNG biến mất khỏi luồng: có `isDeleted`/`isArchived` (máy khách tự ẩn). Không bao giờ xóa cứng (quy tắc 8).
- Máy khách lưu `rev` đã xử lý xong; mất kết nối thì lúc nối lại gọi `/sync` từ `rev` đó.

## 4. Thao tác ghi
`POST /ops` `{ "ops": [ { "opId": "uuid", "type": "...", ... }, ... ] }` (tối đa 50) → 
`{ "results": [ { "opId": "uuid", "ok": true, "rev": 1235, "result": { ... } }, { "opId":"..", "ok": false, "error": {"code":"conflict","message":".."} } ] }`.
`opId` là UUID do máy khách sinh; gửi lại cùng `opId` trả lại kết quả cũ, không làm lần hai (lưu 7 ngày).

| `type` | Tham số | Ghi chú |
|---|---|---|
| `scan` | `code`, `capturedAt?` | quyết định + ghi trong MỘT giao dịch; xem mục 5 |
| `setStatus` | `id`, `status`, `expectedStatus?` | đổi thủ công; có `expectedStatus` thì chỉ ghi khi trạng thái hiện tại khớp, không thì `conflict` |
| `editNote` | `id`, `note?`, `userNote?` | ghi lại lịch sử sửa |
| `setWatch` | `id`, `on`, `reason?` | theo dõi / bỏ theo dõi |
| `archive` / `unarchive` | `id` | |
| `delete` / `restore` | `id` | xóa mềm |
| `editCell` | `id`, `field`, `value` | sửa ô (`platformStatus`, `carrier`, `shipDate`, `returnDate`, `recvDate`, `returnedAt`, `deadline`, `orderType`, `price`, `note`, `userNote`, `watchlistReason`) |
| `rwRemove` / `rwRestore` | `id` | bỏ khỏi / khôi phục vào Bảng Hàng Hoàn Về (không xóa đơn); đơn ngoài bảng thì `not_found` |

`GET /parcels/{id}/history` → nhật ký trước/sau của kiện `[{at, action, deviceName, before, after}]`, mới nhất trước, tối đa 200 dòng.

Mọi thao tác ghi vào `audit_log` (ai, lúc nào, giá trị cũ → mới); không bao giờ ghi đè mất dấu.

## 5. Quét nhận kiện
Op `scan` `{ "type":"scan","opId":"..","code":"spx123" }` → `result`:
```json
{ "outcome": "received", "ack": true, "message": "Đã nhận kiện.", "parcel": { ... }, "receivedBy": "Điện thoại kho 1", "receivedAt": "25/11/2026 14:30:12" }
```
`outcome` ∈ `received` | `alreadyReceived` | `ambiguous` | `notFound` | `needsManualCheck` | `error`. `ack` là `true` CHỈ khi máy chủ đã ghi bền (quy tắc 6). `alreadyReceived` kèm `receivedBy`/`receivedAt` của lượt nhận trước (hai máy cùng quét một kiện thì chỉ máy đến trước nhận được).
Quyết định theo `cloud/core` (`decide`), chuẩn đối chiếu `cloud/golden/scan-vectors.json`. Chỉ xét kiện `isArchived=false` và `isDeleted=false`. Ghi bằng điều kiện trạng thái cũ (quy tắc nhận kiện A không nhận B/C giữ nguyên).

## 6. Ảnh
Điện thoại là nơi duy nhất chụp. Máy tính chỉ xem.
- `PUT /photos/{photoId}?parcelId=<id>&mime=image/jpeg&kind=full|thumb` (thân là byte ảnh; điện thoại tự thu nhỏ: bản `full` ≤ 400 KB, bản `thumb` ~300 px; máy chủ từ chối > 1 MB) → `{ "ok": true, "photoId": "...", "sha256": "..." }`. `photoId` gồm chữ, số, `_`, `-` (6–80 ký tự). Máy chủ chỉ nhận ảnh MỚI khi chính thiết bị này vừa quét xác nhận kiện đó (`received`/`alreadyReceived`) trong vòng **15 phút**; không thì `409`. Thiết bị loại `pc` bị `403` (máy tính chỉ xem). Gửi bản `full` xong thì kiện được gắn `photoId` này (các máy khác nhận qua `/sync`). Gửi `thumb` sau cùng `photoId`. Lưu ở R2.
- `GET /photos/{photoId}?size=thumb|full` → byte ảnh, có `Cache-Control: private, max-age=2592000` (máy khách lưu tạm).
- `GET /parcels/{id}/photos` → `[{photoId, takenAt, deviceName}]`. Thêm `?video=1` để kèm video khiếu nại (app không biết video thì không thấy).
- Video khiếu nại (29/12/2026): cùng đường `PUT /photos/{id}` với `purpose=complaint`, mã bắt đầu `kn-video-`, `mime=video/mp4|video/quicktime`, tối đa 40 MB, giữ 60 ngày; gửi video trước, ảnh bìa (`kind=thumb`, JPEG) sau.
- Gửi tệp theo phần (31/12/2026, vì nhà mạng giới hạn tốc độ mỗi kết nối tới workers.dev): `PUT /photos/{id}/parts/{n}` (n từ 0, tối đa 200 phần, mỗi phần ≤ 1 MB, gửi nhiều kết nối cùng lúc), rồi `PUT /photos/{id}?<tham số như cũ>&parts=N&size=<tổng byte>` không có thân. Thiếu phần hoặc sai tổng → `409 parts_missing`, chưa lưu gì. Gọi lại lệnh cuối là an toàn. Phần bỏ dở quá 1 ngày tự xóa.
- Ảnh tự xóa sau **90 ngày** (Cron của Worker); xóa là thao tác duy nhất được phép xóa cứng và được ghi `audit_log`.
- Tối ưu về sau (không bắt buộc): đường dẫn ký sẵn thẳng với R2 để không tính yêu cầu Worker.

## 7. Nhập đơn (Apps Script / máy tính)
`POST /import` `{ "source": "sheet"|"file"|"folder"|"salework", "signature": "<chữ ký nguồn>", "parcels": [ { ...Parcel không có rev/updatedAt, "hash": "..." } ] }` (tối đa 500 kiện/lần) → `{ "added": 3, "updated": 2, "unchanged": 495, "rejected": [ { "id": "...", "reason": "..." } ] }`.
- Upsert theo `id` (khóa kiện); nhập lại cùng kiện thì **cập nhật**, không cộng lặp sản phẩm (quy tắc 5). Kiện `hash` trùng hash hiện có thì bỏ qua, không ghi.
- Không ghi đè trường do người dùng sửa tay trên cloud (`userNote`, `isWatchlist`, `watchlistReason`, trạng thái nhận đã `Hàng đã trả`) trừ khi nguồn nói rõ; quy tắc gộp chi tiết nằm ở bộ gộp phía nguồn (`SheetPipeline`/`ParcelMerge`), không đoán ở máy chủ.
- Tuỳ chọn `returnWatch: [{id, since, off}]` (≤ 2.000): dấu Bảng Hàng Hoàn Về của dữ liệu cũ; chỉ THÊM khi chưa có, không đổi dòng đã có; kiện không tồn tại bị bỏ qua; kết quả có `returnWatchAdded`.
- `GET /import/state?source=sheet` → `{ "signature": "...", "lastRunAt": 1764000000000, "parcelCount": 4962 }` để nguồn bỏ qua vòng không đổi.
- Quyền: khóa nhập riêng cho Apps Script (`X-Import-Key`, Worker secret `IMPORT_KEY`, chỉ gọi được `/import*`); thiết bị `owner`/`staff` cũng gọi được.

## 8. Thời gian thực
`GET /ws?token=<token>` (nâng cấp WebSocket). Máy chủ gửi `{"t":"rev","rev":1235}` khi có thay đổi và `{"t":"quota","level":"warn"|"stop"}` khi gần/hết hạn mức; máy khách nhận `rev` mới thì gọi `/sync`. Máy khách gửi `{"t":"ping"}` mỗi 30 giây, nhận `{"t":"pong"}`. **Mất WebSocket > 20 giây = trạng thái MẤT KẾT NỐI** (khóa ghi); nối lại thì `/sync` từ `rev` đã lưu rồi mở khóa.

## 9. Hạn mức
`GET /quota` → `{ "day": "2026-11-25", "requests": { "used": 8200, "limit": 100000 }, "rowsWritten": { "used": 5100, "limit": 100000 }, "rowsRead": {"used": 90000, "limit": 5000000}, "level": "ok"|"warn"|"stop" }`. `warn` ≥ 70%, `stop` ≥ 98% (từ chối ghi không khẩn cấp, vẫn cho quét). Số liệu là **đếm của chính ứng dụng** (ước lượng), không phải số của Cloudflare.

## 9b. Cổng AI (khóa Groq/Gemini chỉ nằm trên cloud)
- `POST /ai/groq/chat/completions` và `POST /ai/gemini/chat/completions`: nhận NGUYÊN thân yêu cầu kiểu OpenAI (`model`, `messages`, `tools`, `tool_choice`, `temperature`...) rồi chuyển tiếp tới nhà cung cấp bằng khóa của cloud; trả lại đúng mã trạng thái, thân và `Retry-After` của nhà cung cấp.
- Máy khách dùng lại NGUYÊN logic gọi AI hiện có (chuỗi mô hình dự phòng, chờ khi 429 ngắn, lọc công cụ cho Gemini...), chỉ đổi địa chỉ gốc sang `<worker>/v1/ai/<groq|gemini>` và dùng **token thiết bị** thay cho khóa API. Công cụ AI vẫn chạy trên máy khách với dữ liệu đã đồng bộ (không gửi tên/SĐT/địa chỉ).
- `GET /ai/status` → `{ groq: bool, gemini: bool, usedToday, dailyLimit }` (khóa nào đã cấu hình; số lượt hỏi hôm nay cho cả cửa hàng).
- Lỗi: `503 ai_not_configured` (chưa đặt khóa), `429 ai_quota` (hết lượt AI trong ngày, mặc định 3.000, biến `AI_DAILY_LIMIT`), `429 quota_exceeded` (hết hạn mức cloud), `422 invalid` (rỗng hoặc > 1 MB), `503 unavailable` (không tới được nhà cung cấp).
- Cloud KHÔNG ghi lại nội dung hỏi/đáp; chỉ đếm số lượt trong ngày.

## 10. Trạng thái kết nối phía máy khách
`connected` (WebSocket sống, /sync đã bắt kịp) · `syncing` (đang lấy thay đổi) · `connecting` · `disconnected` (MẤT KẾT NỐI, khóa ghi, chỉ xem dữ liệu đã tải kèm nhãn "chỉ xem") · `unpaired` (chưa ghép) · `revoked` (token bị thu hồi).

## Tự lấy đơn chờ hoàn từ Salework (28/12/2026)
- Lịch 10:00, 13:00, 17:00, 22:00 giờ Việt Nam. Bí mật: `SALEWORK_USER`, `SALEWORK_PASS` (chủ cửa hàng tự gõ), `SALEWORK_COMPANY` trong `wrangler.jsonc`.
- `GET /v1/salework`: kết quả lượt gần nhất (`ok`, `at`, `orders`, `added`, `updated`, `step`, `message`).
- `POST /v1/admin/salework` (chỉ chủ): `{}` = chạy khô, không ghi; `{"run":true}` = nạp thật ngay; `"force":true` = chạy lại sau khi đã sai đăng nhập; `"list":true` (chạy khô) = kèm danh sách kiện.
  `{"packed":true,"days":14,"orders":["MÃ"]}` (29/12/2026): đối chiếu đơn hủy Shopee đã quét đóng gói trên Salework với app, trả danh sách còn thiếu, không ghi; thêm `"run":true` thì ghi các đơn thiếu (loại "Huỷ sau chuẩn bị"). Cùng lượt sửa giờ hủy: đơn hủy đang mang giờ khách đặt được thay bằng mốc "HỦY" trên Salework (`dated`); `"datesOnly":true` = chỉ sửa giờ, không thêm đơn. Mỗi lượt (đơn hủy Shopee, đơn chờ hoàn TikTok) còn ghi `extra.packedBy`, `extra.packedAt` = người và giờ quét đóng gói trên Salework (`packSet` = số kiện vừa ghi). Tự chạy sau mỗi lượt 10h, 13h, 17h, 22h.
- Danh sách thiếu, 0 đơn, hoặc có mã không phải TikTok: không nạp. Lỗi mạng: thử lại sau 5 phút, tối đa 3 lần. Bị từ chối đăng nhập: không thử lại, 3 lượt liền thì ngừng. Lỗi được báo trong mục gợi ý của hai app.
- Đơn Shopee do Shopee giao: chạy ngay sau mỗi lượt TikTok thành công, đọc đơn chờ hoàn 60 ngày, đơn có `fulfillment_flag = fulfilled_by_shopee` mà còn chờ thì thành "Không cần nhận". Gọi tay: `{"shopee":true}` = chạy khô, thêm `"run":true` = ghi thật, `"all":true` = đọc cả đơn đã hoàn kho, `"days"` tối đa 90. Kết quả ở `GET /v1/salework`, mục `shopee`.

Đơn TikTok hoàn một phần: mỗi lượt lấy đơn, cloud tra trang "Yêu cầu hoàn" của Salework theo từng mã đơn (tối đa 12) và ghi `returnedQty` đúng món khách trả; không khớp chắc chắn thì để 0 và giữ cờ `isPartialReturn`. Kết quả có `partialOrders`, `partialFixed`, `partialUnknown`. `{"requests":true,"days":N}`: chỉ đọc danh sách yêu cầu hoàn.

Đơn hủy Shopee do Shopee giao: 1 phút sau phần đơn hoàn, cloud đọc trang Đơn hủy ("XÁC NHẬN HỦY", 60 ngày) và đánh dấu như đơn hoàn; kết quả ở `GET /salework` > `cancelled`. Chạy tay: `{"cancelled":true}` = chạy khô, thêm `"run":true` = ghi thật.

Món khách trả của đơn TikTok từ 2 món (29/12/2026): 1 phút sau phần đơn hủy, cloud tra trang "Yêu cầu hoàn" cho MỌI đơn còn chờ từ 2 món (cả đơn cũ và đơn Salework không gắn cờ hoàn một phần), mỗi đợt 25 đơn, cách nhau 1 phút, rồi ghi `returnedQty`: trả 1 ghi 1, trả đủ ghi đủ. Không có yêu cầu (`none`) hoặc món không khớp chắc chắn (`unsure`) thì để nguyên. Kết quả ở `GET /salework` > `items`. Chạy tay: `{"items":true}` = chạy khô, thêm `"run":true` = ghi thật; `next` khác rỗng thì gọi tiếp với `"after":"<next>"`.

Khách gửi trả mỗi món một kiện (mỗi yêu cầu hoàn một mã vận đơn): bước tra món trả thêm một dòng "Chưa về" cho mã kiện chưa có trên app (`split`), mỗi dòng chỉ tính món của kiện đó; mã đã bị người dùng xóa thì không thêm lại. `"days":N` = soát thêm đơn đã nhận trong N ngày (lượt 22:00 tự soát 14 ngày; `"orders":[...]` = chỉ các mã đơn này), chỉ để tách kiện, không đổi trạng thái đã nhận.

Sửa một món của đơn (29/12/2026): `{"type":"setItemInfo","id":...,"index":0,"edit":true,"was":{"product","color","size"},"product","color","size"}`. Chỉ bắt buộc có tên. `was` khác dữ liệu trên cloud thì trả `conflict`. Giữ số lượng, nạp lại đơn không đổi lại, có nhật ký.
