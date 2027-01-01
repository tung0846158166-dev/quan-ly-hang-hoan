# BÀN GIAO - Quản lý hàng hoàn v2 (chốt 02/01/2027)

Bản chốt: **máy tính 2.11.1**, **iPhone 196**, **cloud 44f6c2dc**, mã nguồn ở commit `dd8d9a7`, nhánh `v2-rewrite`.
(Nội dung bàn giao cũ tháng 11/2026 nằm trong lịch sử git của tệp này.)

## PHẦN 1 - CHO NGƯỜI DÙNG

### Tải và cài
| Máy | Tệp |
|---|---|
| Máy tính chính (nạp đơn, sao lưu) | https://github.com/tung0846158166-dev/quan-ly-hang-hoan/releases/download/pc-v2-2.11.1/QuanLyHangHoan-v2-2.11.1-may-chinh-setup.exe |
| Máy tính phụ | https://github.com/tung0846158166-dev/quan-ly-hang-hoan/releases/download/pc-v2-2.11.1/QuanLyHangHoan-v2-2.11.1-may-phu-setup.exe |
| iPhone (cài bằng Sideloadly hoặc AltStore, cài đè, đừng xóa app cũ) | https://github.com/tung0846158166-dev/quan-ly-hang-hoan/releases/download/ios-v2-build-196/QuetHangHoan-v2-v2.0.0.ipa |

- Máy tính tự hỏi cập nhật khi có bản mới. iPhone phải tự tải và cài đè.
- Thêm máy mới: trên máy tính chính vào Cài đặt > Cloud > Tạo mã ghép cho máy khác, rồi gõ mã 6 số vào máy mới.

### Việc hằng ngày
1. Đơn tự vào app: Google Sheet gửi đơn Shopee; cloud tự lấy từ Salework lúc 10h, 13h, 17h, 22h, máy tính không cần mở. File Viettel Post thì nạp tay trên máy tính chính.
2. Hàng về: quét mã trên kiện. Một đơn có nhiều kiện thì quét từng kiện.
3. Mở kiện thấy hàng bẩn, rách, sai, thiếu: bấm Hàng có vấn đề, rồi Khiếu nại, thêm ảnh hoặc video.
4. Mỗi sáng xem mục **Cần khiếu nại**. App không tự gửi lên sàn: chép nội dung soạn sẵn rồi dán vào trang người bán.
5. Cần cách làm cụ thể thì hỏi nút Trợ lý AI trong app.

### Cần nhớ
- Shopee: 2 ngày từ lúc hàng về. TikTok: hạn trong app là **dự kiến** và đã lấy sớm 1 ngày; hạn đúng xem trên Seller Center.
- App chỉ nhắc, không bao giờ tự đổi đơn thành "đã nhận" hay "bị mất".
- Cloud miễn phí có hạn mức mỗi ngày. Nếu báo hết thì mở lại lúc 07:00; lượt quét trên iPhone được giữ lại và tự gửi sau.
- Ảnh thường trên cloud giữ 90 ngày, video 60 ngày. Muốn giữ lâu thì tải về.

## PHẦN 2 - CHO NGƯỜI LÀM KỸ THUẬT

### Cấu trúc
- `v2/`: máy tính, C# .NET 10 + WPF + SQLite. `Core` (nghiệp vụ, không tham chiếu WPF), `Data` (SQLite, cloud, nạp đơn, AI), `App` (MVVM).
- `ios-app/`: iPhone, SwiftUI; lõi có test ở `ScannerCore`.
- `cloud/worker`: Cloudflare Worker `qlhh-cloud` + Durable Object (SQLite) + R2 (ảnh). **Cloud là nguồn dữ liệu gốc**, các máy giữ bản sao.
- `cloud/ai-shared/gen.cjs`: quy tắc và hướng dẫn của Trợ lý AI. Đổi menu hay quy định thì sửa ở đây rồi chạy `node cloud/ai-shared/gen.cjs`.
- `cloud/sheet-script`: Apps Script của Sheet PHỤ (sheet gửi đơn lên cloud). Không sửa Sheet chính.
- Thư mục gốc (`main.js`, tệp HTML...) là app Electron CŨ, chỉ để tham khảo.
- Quy tắc nghiệp vụ bất biến: `AGENTS.md`. API: `cloud/API.md`. Triển khai từ đầu: `cloud/DEPLOY.md`.

### Phát hành
- Máy tính: sửa `v2/VERSION` + `v2/CHANGELOG-latest.md`, đẩy `v2-rewrite`; GitHub tự dựng bộ cài, app tự cập nhật.
- iPhone: đẩy thay đổi trong `ios-app/**`; GitHub chạy test rồi ra bản `ios-v2-build-N`. Swift chỉ biên dịch được trên GitHub.
- Cloud: trong `cloud/worker` chạy `npx tsc --noEmit -p .`, `npx vitest run` (khoảng 5 phút), rồi `npx wrangler deploy`. Chờ khoảng 4 phút mới thử, phần lưu dữ liệu còn chạy mã cũ.
- Test máy tính: `dotnet build -c Debug` rồi `dotnet test` trong `v2/`.

### Dữ liệu và khóa
- Máy tính: `%LOCALAPPDATA%\QuanLyHangHoan\v2` (`data.db`, `stock.db`, `backups/`). Bản sao toàn bộ cloud mỗi ngày: `backups/cloud/<ngày>`.
- Khóa cloud trên máy chủ dự án: `cloud/worker/.secrets.local` (không có trong git). Các khóa đặt trên Cloudflare: `BOOTSTRAP_KEY`, `IMPORT_KEY`, `JOIN_KEY`, `SALEWORK_USER`, `SALEWORK_PASS` và khóa các dịch vụ AI.
- Kho GitHub đang **công khai**: không đưa khóa, mã đơn hay thông tin khách vào mã nguồn, test, tài liệu.

### Bẫy đã gặp
- Gọi Salework dồn dập (khoảng 30 lần trong nửa giờ) thì bị tạm chặn đăng nhập khoảng 20 phút. Chỉ đọc, không gọi lệnh ghi.
- Mỗi lần quét cả bảng kiện trên cloud tốn khoảng 14.500 lượt đọc; trần 5 triệu/ngày. Xem `GET /v1/quota` (`byTask`).
- Thêm khóa do cloud ghi vào kiện thì phải tăng `CloudReplica.FieldsVersion` (máy tính) và sửa `RowsCache` (iPhone).
- Câu chữ hạn khiếu nại ở `ReturnProgress.cs` và `ReturnProgress.swift` phải giống nhau; số ngày nằm ở `cloud/worker/src/salework.ts`.

## PHẦN 3 - TÌNH TRẠNG LÚC CHỐT

**Đã kiểm:** cloud 340 test đạt (một test quá giờ khi máy bận, chạy lại đạt); máy tính 1.262 test đạt; iPhone test và build trên GitHub đạt; máy tính chính đang chạy 2.11.1; Salework đăng nhập được.

**Chưa kiểm:** bản iPhone 196 trên máy thật; thông báo khiếu nại 8 giờ sáng chạy thật.

**Còn mở, không chặn việc dùng:**
1. Khoảng 180 kiện nhận từ 22 đến 30/12 chưa lên kệ vì chưa nhận ra mã hàng. Cần chủ shop chốt: áo in hoàn về để chung kệ với áo trơn hay để riêng.
2. Khoảng 213 kiện khách đã hủy yêu cầu trả, có thể đánh dấu để danh sách gọn hơn.
3. Sổ kho đầy đủ (nhập, xuất, kiểm kê) đã làm nhưng đang ẩn: máy tính ở Cài đặt > Hiện đầy đủ tính năng kho.
4. Khóa các dịch vụ AI chưa đổi sau đợt gỡ mã độc 28/12/2026; nên đổi khi bàn giao.
