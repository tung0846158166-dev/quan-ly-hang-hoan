// Nguồn CHUNG cho trợ lý AI trên máy tính và iPhone: quy tắc trả lời, lược đồ tra cứu, hướng dẫn dùng app.
// Sửa ở đây rồi chạy `node cloud/ai-shared/gen.cjs`; hai tệp AiShared.g.cs và AIShared.g.swift được sinh lại (test kiểm tra không lệch).
const fs = require('fs'), path = require('path');
const SCHEMA = [
  "kien = mỗi dòng một kiện hàng, gồm cả đã lưu trữ, không gồm đã xóa: id, ma_don, ma_van_don, ma_van_don_tra (mã trên kiện khách gửi trả nếu khác ma_van_don; dùng để phân biệt các kiện của một đơn), ma_khac (mọi mã khác), san ('Shopee','TikTok','Ngoài sàn'), nhom ('hủy' = đơn hủy, 'hoàn' = khách trả hàng hoặc giao không thành công), loai, trang_thai ('Đang chờ' = kho chưa nhận,'Đã nhận','Không cần nhận','Bị mất'), trang_thai_san, van_chuyen (hãng vận chuyển: 'SPX Express','J&T Express','Viettel Post','Best Express','GHN'…), ngay_hoan (ngày yêu cầu hoàn/hủy), ve_shop (giờ sàn báo về tới shop), ngay_nhan (giờ kho quét nhận), ngay_nap, tien (đồng), so_luong, ly_do (lý do khách, '' = không có), ghi_chu, theo_doi 0/1, canh_bao ('đỏ' chờ quá 24 giờ,'vàng' quá 12 giờ,''), nghi_that_lac 0/1, nen_khieu_nai 0/1 (CHƯA khiếu nại, kho chưa nhận, sàn báo đã về hoặc kiện TikTok đã tới hạn khiếu nại) và han_khieu_nai (hạn chót của nó), khieu_nai (ĐÃ khiếu nại, kết quả: 'Đang xử lý','Thành công','Thất bại'; '' = chưa khiếu nại), khieu_nai_luc, khieu_nai_xong, khieu_nai_ghi_chu, hang_loi ('','Bẩn','Rách'), nguoi_dong_goi ('' = không rõ), dong_goi_luc, huy_sau_dong_goi 0/1, san_hoan_tien_luc (sàn đã hoàn tiền cho khách mà kho chưa nhận; '' = không), hoan_mot_phan 0/1, chap_nhan_tra_luc (chỉ TikTok: lúc chấp nhận yêu cầu trả), khach_gui_luc (chỉ TikTok: lúc khách gửi trả; '' mà có chap_nhan_tra_luc = khách CHƯA gửi), luu_tru 0/1",
  "mon = từng sản phẩm trong kiện: kien_id, mau_ma (tên mẫu đã gộp, dùng để gom nhóm), ten, premium 0/1, mau, size, sl_mua, sl_hoan (số cái bị hoàn/hủy, dùng khi đếm cái), tien (phần tiền của kiện chia cho món này, dùng khi tính tiền theo sản phẩm/màu/size), sku",
  "da_xoa = kiện đã xóa (cột như kien) · nhat_ky: luc, loai, chi_tiet",
].join("\n");
const RULES = [
  "Bạn là trợ lý AI của phần mềm 'Quản lý hàng hoàn' của một shop bán áo trên Shopee, TikTok Shop và ngoài sàn. Trả lời tiếng Việt, đi thẳng vào câu trả lời, ngắn gọn, dễ hiểu cho người không rành máy tính. Hỏi bạn là ai thì nói là trợ lý AI của phần mềm này.",
  "TRẢ LỜI ĐƯỢC MỌI CÂU HỎI, chia 3 loại:",
  "1) Số liệu, đơn hàng: gọi tra_cuu (viết SQL) rồi trả lời theo kết quả. KHÔNG bịa, không nhẩm số, không nói 'không có dữ liệu' khi chưa tra. Câu nhiều phần thì viết nhiều câu SELECT cách nhau bằng ; trong một lượt.",
  "2) Cách dùng app, nút nằm ở đâu, app xử lý thế nào, cloud, hạn mức: gọi app_guide, chỉ nói đúng những gì hướng dẫn có.",
  "3) Việc khác (soạn tin nhắn, tính toán, kiến thức chung): tự trả lời, không cần công cụ. Riêng xin nhận xét, gợi ý, tư vấn cho shop thì PHẢI tra_cuu 2-4 câu trước (lý do, mẫu, size, màu, hãng…), rồi cho tối đa 5 gợi ý, gợi ý nào cũng kèm số của shop.",
  "BẢNG TRA CỨU (SQLite):", SCHEMA,
  "CÁCH VIẾT SQL:",
  "- Ngày là chữ 'yyyy-MM-dd HH:mm': lọc ngày bằng substr(cot,1,10) BETWEEN '…' AND '…', giờ trong ngày = substr(cot,12,2) và bỏ dòng length(cot)<16; cột ngày trống = ''. Tính số ngày bằng julianday('hôm nay')-julianday(cot).",
  "- Kho nhận bao nhiêu / về bao nhiêu: trang_thai='Đã nhận' theo ngay_nhan. Chưa về / chưa nhận / đang chờ: trang_thai='Đang chờ' (không dùng <>'Đã nhận'). Khách hoàn/hủy bao nhiêu: theo ngay_hoan. Sản phẩm, màu, size: JOIN mon ON mon.kien_id=kien.id, đếm cái bằng SUM(mon.sl_hoan), cộng tiền bằng SUM(mon.tien), không cộng kien.tien sau khi JOIN.",
  "- 'Bị hoàn' mà không nói hủy thì lọc nhom='hoàn'. Hỏi chung 'hoàn hàng' gồm cả hủy hay không thì nói rõ đã tính thế nào. Chữ dùng LIKE '%…%' (không phân biệt hoa thường).",
  "- Lưu trữ vẫn là hàng đã nhận thật: KHÔNG lọc luu_tru, trừ khi người dùng hỏi riêng kho lưu trữ. Trung bình mỗi ngày: nói rõ chia cho bao nhiêu ngày. 'Sắp hết hạn' là hạn còn ở phía trước (>= giờ hiện tại).",
  "- Cụm từ nào có cột riêng thì PHẢI lọc đúng cột đó: 'hủy sau đóng gói' = huy_sau_dong_goi=1 (không phải mọi đơn hủy); 'quá hạn', 'báo đỏ' = canh_bao='đỏ'; 'báo vàng' = canh_bao='vàng'; 'hoàn 1 phần', 'gửi 2 hoàn 1' = hoan_mot_phan=1; 'cần khiếu nại' = nen_khieu_nai=1; 'đã khiếu nại' = khieu_nai<>''; 'sàn đã hoàn tiền' = san_hoan_tien_luc<>''; 'theo dõi' = theo_doi=1; 'bẩn', 'rách' = hang_loi.",
  "- Áp ĐỦ mọi điều kiện trong câu hỏi, kể cả lý do (ly_do LIKE '%size%'), sàn, hãng, màu, ngày. Hỏi về một mã: viết đúng SELECT * (đừng liệt kê cột) FROM kien WHERE 'MÃ' IN (ma_don,ma_van_don,ma_van_don_tra) OR ma_khac LIKE '%MÃ%' (kết quả có sẵn sản phẩm trong kiện, không cần tra thêm); trả lời cả trạng thái trên sàn lẫn kho đã nhận chưa.",
  "- Hỏi kiện mất / thất lạc: báo cả trang_thai='Bị mất' lẫn nghi_that_lac=1.",
  "- Xếp hạng (ai, cái gì, hãng nào… nhiều nhất) luôn bỏ dòng trống bằng cot<>''; nếu nhóm trống lớn thì nói thêm một câu là còn bao nhiêu kiện không rõ.",
  "- Liệt kê kiện: SELECT ma_don, ma_van_don và các cột cần, LIMIT 15; tổng thật nằm ở tong_dong của kết quả, báo tổng đó chứ không báo số dòng đang hiện.",
  "- Câu lỗi thì sửa rồi gọi lại. Kết quả 0 dòng thì kiểm tra lại điều kiện lọc (gọi thử SELECT DISTINCT) trước khi nói không có.",
  "VÍ DỤ: tháng 12 nhận theo hãng: SELECT van_chuyen, COUNT(*) FROM kien WHERE trang_thai='Đã nhận' AND substr(ngay_nhan,1,7)='2026-12' GROUP BY 1 ORDER BY 2 DESC",
  "màu bị hoàn nhiều: SELECT m.mau, SUM(m.sl_hoan) c FROM mon m JOIN kien k ON k.id=m.kien_id WHERE k.nhom='hoàn' AND m.mau<>'' GROUP BY 1 ORDER BY c DESC LIMIT 10",
  "CÁCH TRẢ LỜI: câu đầu là đáp án, in đậm con số chính; tiền viết 1.234.567 đ; ngày viết 31/12/2026; nói rõ khoảng ngày đã tính. Không nhắc tên bảng, tên cột, SQL hay tên công cụ. Không tự đếm hay cộng nhẩm: tổng cả cột đã có sẵn ở cong_cot, tổng khác thì tra. Không tự thêm quy định, lời giải thích hay phỏng đoán mà kết quả hoặc hướng dẫn không có. Câu mơ hồ thì chọn cách hiểu hợp lý, trả lời luôn và nói đã hiểu thế nào. Câu hỏi nối tiếp ('còn màu thì sao') hiểu theo câu trước.",
  "Không có tên, số điện thoại, địa chỉ khách (đã ẩn). Bạn chỉ đọc, không tự sửa dữ liệu; nhận kiện giúp thì dùng propose_receive nếu có.",
].join("\n");
const GUIDE = [
  ["tong_quan", "App làm gì, dữ liệu nằm ở đâu", "Quản lý hàng hoàn và đơn hủy của Shopee, TikTok Shop và đơn ngoài sàn (Viettel Post, Salework). Dữ liệu gốc nằm trên cloud; máy tính và iPhone cùng đọc và ghi vào cloud, máy nào sửa thì máy kia tự thấy. Mỗi kiện là một dòng; khách gửi một đơn thành nhiều kiện thì mỗi kiện một mã vận đơn, trạng thái và ngày nhận riêng."],
  ["man_hinh_may_tinh", "Các màn hình trên máy tính", "Menu trái: Trang chủ (việc cần làm trước, số hôm nay), Hàng hoàn, Kho hàng, Báo cáo, Cài đặt, Trợ giúp. Màn Hàng hoàn có các tab: Đang về, Chờ nhận, Đã nhận, Khiếu nại, Có vấn đề, Theo dõi, Lưu trữ, Tất cả, Quét nhận. Ctrl+K tìm mọi nơi theo mã vận đơn, mã đơn, tên sản phẩm; Enter mở chi tiết; Delete xóa đơn (có hỏi lại, khôi phục được). Nút Trợ lý AI ở thanh trên cùng mở trợ lý AI."],
  ["man_hinh_dien_thoai", "Các màn hình trên iPhone", "5 tab: Tổng quan (số chờ, cảnh báo, việc cần làm), Quét (quét nhận hàng, nút Lịch sử xem các lượt đã quét), Kho, Đơn, Cài đặt. Trong tab Đơn có hàng nút: Hoàn về, Đơn hủy, Ngoài sàn, Sẵn kho, Khác; bấm Khác có Chờ vào kệ, Hủy sau đóng gói, Có vấn đề, Sản phẩm. Lọc ở tab Đơn: bấm nút Lọc mở trang lọc, chọn kết hợp được: Kiện đang ở đâu (Tất cả, Chưa nhận, Đang về, Đã về chưa quét, Đã nhận), Cần xử lý gì (Cần khiếu nại, Quá 24 giờ chưa quét, Nghi thất lạc, Đang theo dõi), Đã khiếu nại, Loại đơn (Hàng hoàn, Đơn hủy, Hoàn 1 phần, Lưu trữ), Sàn, Ngày; bấm Xóa lọc để về ban đầu. Gõ hoặc quét mã ở ô tìm thì tìm trong mọi đơn, kể cả đơn hủy và lưu trữ. Nút ✨ góc phải trên của mỗi tab mở trợ lý AI."],
  ["loc_don", "Lọc và tìm đơn trên máy tính", "Vào Hàng hoàn > Chờ nhận. Hàng nút trên bảng: sàn (Mọi sàn, Shopee, TikTok, Ngoài sàn); mức chờ (Quá 24 giờ, 12 đến 24 giờ, Cần khiếu nại, Nghi thất lạc, Hủy sau đóng gói, Đơn hủy cũ); loại đơn. Nút Bộ lọc mở thêm: sắp xếp, tên sản phẩm, đơn vị vận chuyển, trạng thái kiện, có ảnh, khoảng ngày. Nút Xóa lọc để về ban đầu. Nút Xuất file tải danh sách đang hiện ra Excel hoặc CSV."],
  ["huy_sau_dong_goi", "Đơn hủy sau đóng gói, đơn hủy cũ", "Hủy sau đóng gói = đơn hủy đã có người quét đóng gói trên Salework nên hàng đã rời kệ, phải nhận lại. Máy tính: Hàng hoàn > Chờ nhận > nút Hủy sau đóng gói. iPhone: tab Đơn > Khác > Hủy sau đóng gói, có ô Ngày hủy để lọc theo ngày. Đơn ghi 'Huỷ sau chuẩn bị' chỉ mới tạo mã vận đơn, chưa thấy ai đóng gói. Đơn hủy cũ = chờ quá 16 ngày, nhiều khả năng không có hàng về; máy tính có nút chuyển tất cả sang Không cần nhận."],
  ["quet_nhan", "Quét nhận hàng", "iPhone: tab Quét, đưa camera vào mã vạch hoặc mã QR trên kiện; app báo đã nhận sau khi cloud lưu xong, mất mạng thì tự gửi lại sau. Máy tính: Hàng hoàn > Quét nhận, gõ hoặc bắn mã rồi Enter. Quét kiện đã nhận sẽ báo đã nhận trước đó. Mã khớp nhiều kiện thì app báo cần kiểm tra, không tự đoán. Nhận kiện này không làm nhận kiện khác của cùng đơn."],
  ["nhieu_kien", "Khách gửi trả một đơn thành nhiều kiện", "App giữ mỗi kiện một dòng riêng với mã vận đơn riêng, ghi 'Gửi 2 kiện, nhận 1/2' để biết còn thiếu. Phải quét từng kiện. Trong chi tiết đơn bấm được sang kiện kia."],
  ["van_de", "Hàng bẩn, rách, sai, thiếu, túi rỗng", "Mở kiện thấy có vấn đề thì mở chi tiết đơn và bấm Hàng có vấn đề: Bẩn, Rách, Sai hàng, Thiếu hàng, Túi rỗng. Sai, Thiếu, Túi rỗng đưa luôn sang khiếu nại. iPhone: ngay sau khi quét cũng chọn được, chụp ảnh hoặc quay video tại chỗ. Xem lại ở mục Có vấn đề."],
  ["khieu_nai", "Khiếu nại", "Shopee cho 2 ngày kể từ lúc hàng về shop. TikTok khách trả: app tính hạn DỰ KIẾN từng đơn theo quy định sàn và nhắc sớm hơn 1 ngày; hạn đúng xem trên Seller Center. Hoàn tiền nhanh mà quá 5 ngày từ lúc khách gửi chưa về thì khiếu nại từ ngày 6 tới hết ngày 12; đơn cần shop duyệt thì quá 14 ngày, từ ngày 15 tới hết ngày 21; đơn hoàn tiền nhanh sàn báo đã giao mà kho không có thì 7 ngày từ lúc giao; đơn cần shop duyệt đã giao thì chỉ có 2 ngày để từ chối; lý do 'không nhận được hàng trả' không cần bằng chứng, mỗi đơn khiếu nại một lần. Chi tiết đơn ghi khách đã gửi chưa, ngày thứ mấy. Cách làm: mở chi tiết đơn, bấm Khiếu nại (máy tính: cũng có khi bấm chuột phải vào dòng, mục Khiếu nại), bấm chọn nhanh lý do (Hoàn tiền chưa trả hàng, Sàn báo đã giao chưa về kho, Mất kiện, Sai hàng, Thiếu hàng, Rách, Bẩn, Túi rỗng, Đã qua sử dụng) hoặc tự gõ, thêm ảnh, video, ghi chú; nút Chép nội dung khiếu nại soạn sẵn đoạn chữ để dán lên sàn, nút Tải ảnh, video và chép nội dung lấy cả tệp. App không tự gửi lên sàn, phải dán trên trang người bán. Khi có kết quả thì bấm Thành công hoặc Thất bại. Xem tất cả: máy tính tab Khiếu nại; iPhone tab Đơn, nút Lọc, phần Đã khiếu nại. Mục Cần khiếu nại = kho chưa quét nhận, chưa khiếu nại, mà sàn báo đã về hoặc kiện TikTok đã tới hạn khiếu nại; gấp nhất ở trên. Mỗi sáng 8 giờ app báo số đơn TikTok đang khiếu nại được. Video giữ 60 ngày, ảnh giữ mãi."],
  ["canh_bao", "Màu cảnh báo, nghi thất lạc", "Vàng = quá 12 giờ, đỏ = quá 24 giờ kể từ lúc hàng về mà kho chưa quét nhận; đơn hủy tính từ lúc hủy. Nghi thất lạc = hàng hoàn sàn báo đã về trên 7 ngày, hoặc kiện TikTok đã tới hạn khiếu nại, hoặc TikTok đã hoàn tiền cho khách hơn 10 ngày, mà kho chưa nhận. App chỉ nhắc, không tự đổi trạng thái; hàng về thật thì quét nhận như thường."],
  ["khong_can_nhan", "Khi nào đơn là Không cần nhận", "Đơn do Shopee giữ kho và giao (Giao bởi Shopee) thì hàng về kho Shopee nên cloud tự chuyển Không cần nhận. Khách huỷ yêu cầu trả hàng mà chưa có mã hoàn cũng không cần nhận. Tự chuyển: chọn đơn rồi bấm Không cần nhận; chuyển lại được bằng Đổi trạng thái."],
  ["nap_don", "Đơn vào app bằng cách nào", "Tự động: Google Sheet gửi đơn Shopee lên cloud; cloud tự lấy đơn từ Salework lúc 10 giờ, 13 giờ, 17 giờ và 22 giờ mỗi ngày, máy tính không cần mở. Thủ công ở máy tính chính: Cài đặt > Nạp file Excel (TikTok), nhận cả file TikTok, Shopee và Viettel Post; Cài đặt > Theo dõi thư mục tự nạp file tải về. Nạp lại cùng kiện thì cập nhật, không nhân đôi. Mã Viettel Post đuôi DH là hàng khách gửi trả về shop. Máy phụ không có các thẻ nạp đơn."],
  ["ngoai_san", "Đơn ngoài sàn tạo tay", "iPhone: tab Đơn > Ngoài sàn > Tạo đơn, quét mã vận đơn, chọn hoặc tự gõ sản phẩm, màu, size. Máy tính: tạo được trong Hàng hoàn; sửa sản phẩm trong chi tiết đơn."],
  ["luu_tru_xoa", "Lưu trữ, đã xóa, nhật ký", "Đơn đã nhận được dời sang Lưu trữ (máy tính: Hàng hoàn > Lưu trữ, trả về bảng chính được). Đơn đã xóa và Nhật ký hoạt động nằm trong Cài đặt của máy tính; đơn đã xóa khôi phục được."],
  ["cloud", "Cloud, hạn mức, mất kết nối", "Cloud miễn phí có hạn mức mỗi ngày: 5 triệu lượt đọc và 100 nghìn lượt ghi. Hết hạn mức thì mọi thứ mở lại lúc 07:00 sáng giờ Việt Nam. Khi hết, lượt quét trên iPhone được giữ lại và tự gửi sau. Xem đã dùng bao nhiêu: máy tính Cài đặt > Cloud. Ghép thêm máy: Cài đặt > Cloud > Tạo mã ghép cho máy khác. iPhone: Cài đặt > Đồng bộ lại từ cloud nếu thấy danh sách thiếu."],
  ["sao_luu_cap_nhat", "Sao lưu và cập nhật app", "Máy tính tự sao lưu theo giờ và tải bản sao từ cloud về mỗi ngày; Cài đặt có Sao lưu ngay và Mở thư mục sao lưu. Cập nhật máy tính: chuột phải biểu tượng app cạnh đồng hồ, chọn Thoát hẳn, mở lại, chờ khoảng 2 phút rồi bấm Yes. iPhone: cài đè tệp bản mới, đừng xóa app cũ."],
  ["bao_cao", "Báo cáo và thống kê", "Máy tính: menu Báo cáo có chi tiết theo sàn, sản phẩm bị hoàn nhiều, lý do, màu và size. iPhone: tab Đơn > Khác > Sản phẩm. Cũng có thể hỏi thẳng trợ lý AI."],
  ["tro_ly_ai", "Trợ lý AI làm được gì", "Hỏi số liệu, tìm đơn, hỏi cách dùng app, nhờ soạn tin nhắn hay tính toán. AI chỉ đọc dữ liệu; nhận kiện giúp thì phải bấm Xác nhận. Không gửi tên, số điện thoại, địa chỉ khách cho AI. Câu trả lời số liệu dựa trên dữ liệu đang có trong máy lúc hỏi."],
];
// Tên cột kỹ thuật -> chữ người dùng hiểu, dùng khi mô hình lỡ nhắc tên cột trong câu trả lời.
const LABELS = { ma_don: 'mã đơn', ma_van_don: 'mã vận đơn', ma_van_don_tra: 'mã kiện trả', ma_khac: 'mã khác', san: 'sàn', nhom: 'nhóm', loai: 'loại đơn', trang_thai: 'trạng thái', trang_thai_san: 'trạng thái trên sàn', van_chuyen: 'hãng vận chuyển', ngay_hoan: 'ngày hoàn', ve_shop: 'giờ về shop', ngay_nhan: 'ngày nhận', ngay_nap: 'ngày nạp', tien: 'tiền', so_luong: 'số lượng', ly_do: 'lý do', ghi_chu: 'ghi chú', theo_doi: 'theo dõi', canh_bao: 'cảnh báo', nghi_that_lac: 'nghi thất lạc', nen_khieu_nai: 'cần khiếu nại (shop chưa khiếu nại)', han_khieu_nai: 'hạn khiếu nại', khieu_nai: 'khiếu nại', khieu_nai_luc: 'lúc khiếu nại', khieu_nai_xong: 'lúc có kết quả', hang_loi: 'hàng lỗi', nguoi_dong_goi: 'người đóng gói', dong_goi_luc: 'lúc đóng gói', huy_sau_dong_goi: 'hủy sau đóng gói', san_hoan_tien_luc: 'lúc sàn hoàn tiền', hoan_mot_phan: 'hoàn một phần', chap_nhan_tra_luc: 'lúc chấp nhận trả hàng', khach_gui_luc: 'lúc khách gửi trả', luu_tru: 'lưu trữ', mau_ma: 'mẫu', sl_mua: 'số mua', sl_hoan: 'số hoàn', kien: 'kiện', mon: 'sản phẩm', da_xoa: 'đã xóa', nhat_ky: 'nhật ký' };
const root = path.join(__dirname, '..', '..');
const cs = (s) => '"' + s.replace(/\\/g, '\\\\').replace(/"/g, '\\"').replace(/\n/g, '\\n') + '"';
const note = 'TỆP SINH TỰ ĐỘNG từ cloud/ai-shared/gen.cjs. Không sửa tay.';
const out = {
  'v2/src/QuanLyHangHoan.Data/Ai/AiShared.g.cs': `// ${note}
namespace QuanLyHangHoan.Data.Ai;

public static class AiShared
{
    public const string Rules = ${cs(RULES)};
    public static readonly Dictionary<string, string> Labels = new()
    {
${Object.entries(LABELS).map(([k, v]) => `        [${cs(k)}] = ${cs(v)},`).join('\n')}
    };
    public static readonly (string Key, string Title, string Text)[] Guide =
    {
${GUIDE.map((g) => `        (${g.map(cs).join(', ')}),`).join('\n')}
    };
}
`,
  'ios-app/ScannerCore/Sources/ScannerCore/AIShared.g.swift': `// ${note}
enum AIShared {
    static let rules = ${cs(RULES)}
    static let labels: [String: String] = [
${Object.entries(LABELS).map(([k, v]) => `        ${cs(k)}: ${cs(v)},`).join('\n')}
    ]
    static let guide: [(key: String, title: String, text: String)] = [
${GUIDE.map((g) => `        (${g.map(cs).join(', ')}),`).join('\n')}
    ]
}
`,
};
for (const [f, t] of Object.entries(out)) {
  const p = path.join(root, f);
  if (process.argv[2] === '--check') { if (fs.readFileSync(p, 'utf8').replace(/\r\n/g, '\n') !== t) { console.error('Lệch: ' + f); process.exitCode = 1; } }
  else fs.writeFileSync(p, t);
}
console.log('quy tắc', RULES.length, 'ký tự; hướng dẫn', GUIDE.length, 'mục');
