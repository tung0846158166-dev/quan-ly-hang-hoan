using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;
using Xunit;

namespace QuanLyHangHoan.Tests;

/// <summary>01/01/2027: AI tự viết câu tra cứu trên bản sao chỉ đọc (dữ liệu giả).</summary>
public class AiDatabaseTests
{
    private static readonly DateTime Now = new(2027, 1, 1, 12, 0, 0);

    private static StoredOrder O(string id, string type, string status, Action<Order>? edit = null, bool archived = false, bool deleted = false)
    {
        var o = new Order { Id = id, OrderId = "DON" + id, Track = "VD" + id, Platform = "Shopee", OrderType = type, Status = status, Carrier = "SPX Express", Price = 100_000, ReturnDate = "20/12/2026 08:30:00", Items = { new OrderItem { Product = "Áo Polo STRIPES", Color = "Đen", Size = "L", Qty = 1 } } };
        edit?.Invoke(o);
        return new StoredOrder(o, archived, "", deleted, "", "");
    }

    private static readonly StoredOrder[] Data =
    {
        O("1", "Đơn hủy", "Chưa trả", o => { o.ExtraJson = "{\"packedBy\":\"goi1\",\"packedAt\":\"19/12/2026 09:00\"}"; o.PlatformStatus = "Huỷ sau chuẩn bị · Đã huỷ"; }),
        O("2", "Trả hàng/Hoàn tiền", "Hàng đã trả", o => { o.RecvDate = "15:10:00 05/11/2026"; o.Note = "THẤT THOÁT | Đặt nhầm size"; }, archived: true),
        O("3", "Trả hàng/Hoàn tiền", "Chưa trả", o => { o.ReturnedAt = "31/12/2026 20:00"; o.Note = "Gọi 0912345678 giúp"; o.BuyerNote = "BIMAT"; o.ReturnTrack = "TRA3"; }),
        O("4", "Trả hàng/Hoàn tiền", "Hàng đã trả", o => { o.RecvDate = "31/12/2026"; o.ComplaintStatus = "Thành công"; o.Items[0].Qty = 1; o.Items[0].ReturnedQty = 1; o.Items.Add(new OrderItem { Product = "Áo Polo STRIPES - Premium Cao Cấp", Color = "Nâu", Size = "M", Qty = 1 }); }),
        O("5", "Đơn hủy", "Chưa trả", deleted: true),
    };

    private static AiOrderTools Tools() => new(() => Data, () => Now, (_, _, _) => new[] { new AuditEntry(1, "01/01/2027 08:00:00", "scan", "Quét", "VD3 0912345678") });
    private static JsonObject Ask(AiOrderTools t, string sql) => (JsonObject)JsonNode.Parse(t.Execute("tra_cuu", new JsonObject { ["sql"] = sql }.ToJsonString()).Json)!;
    private static string One(string sql) => Ask(Tools(), sql)["dong"]![0]![0]!.ToString();

    [Theory]
    [InlineData("SELECT COUNT(*) FROM kien", "4")]                                                      // gồm lưu trữ, không gồm đã xóa
    [InlineData("SELECT COUNT(*) FROM da_xoa", "1")]
    [InlineData("SELECT nguoi_dong_goi FROM kien WHERE huy_sau_dong_goi=1", "goi1")]
    [InlineData("SELECT trang_thai_san FROM kien WHERE id='1'", "Huỷ sau đóng gói · Đã huỷ")]
    [InlineData("SELECT ngay_nhan FROM kien WHERE id='2'", "2026-11-05 15:10")]                          // "giờ trước ngày" vẫn đọc đúng
    [InlineData("SELECT ngay_nhan FROM kien WHERE id='4'", "2026-12-31")]                                // chỉ có ngày: không bịa giờ
    [InlineData("SELECT ly_do FROM kien WHERE id='2'", "Đặt nhầm size")]
    [InlineData("SELECT han_khieu_nai FROM kien WHERE nen_khieu_nai=1", "2027-01-02 20:00")]
    [InlineData("SELECT canh_bao FROM kien WHERE id='3'", "vàng")]
    [InlineData("SELECT ma_van_don_tra FROM kien WHERE id='3'", "TRA3")]
    [InlineData("SELECT COUNT(*) FROM mon WHERE mau LIKE '%ĐEN%'", "4")]                                 // không phân biệt hoa thường tiếng Việt
    [InlineData("SELECT COUNT(*) FROM mon WHERE ten LIKE '%ao polo%'", "5")]                             // gõ không dấu
    [InlineData("SELECT SUM(sl_hoan) FROM mon WHERE kien_id='4'", "1")]                                  // mua 2 hoàn 1
    [InlineData("SELECT SUM(mon.tien) FROM mon JOIN kien ON kien.id=mon.kien_id", "400000")]              // tiền theo món cộng lại đúng bằng tiền các kiện
    [InlineData("SELECT COUNT(DISTINCT mau_ma) FROM mon", "1")]                                          // bản Premium cùng mẫu
    [InlineData("SELECT chi_tiet FROM nhat_ky", "VD3 [ẩn SĐT]")]
    [InlineData("WITH x AS (SELECT 1 a) SELECT a FROM x;", "1")]
    public void Answers_any_select(string sql, string expected) => Assert.Equal(expected, One(sql));

    [Fact]
    public void Never_exposes_buyer_note_or_phone_numbers()
    {
        var all = Ask(Tools(), "SELECT * FROM kien").ToJsonString();
        Assert.DoesNotContain("0912345678", all);
        Assert.DoesNotContain("BIMAT", all);
    }

    [Theory]
    [InlineData("DELETE FROM kien")]
    [InlineData("SELECT 1; DROP TABLE kien")]
    [InlineData("ATTACH DATABASE 'x.db' AS x")]
    [InlineData("WITH a AS (SELECT 1) INSERT INTO kien(id) SELECT 'x'")]
    [InlineData("PRAGMA query_only=OFF")]
    [InlineData("SELECT cot_khong_co FROM kien")]
    [InlineData("")]
    public void Rejects_everything_but_one_read(string sql)
    {
        var t = Tools();
        Assert.NotNull(Ask(t, sql)["error"]);
        Assert.Equal("4", Ask(t, "SELECT COUNT(*) FROM kien")["dong"]![0]![0]!.ToString());
    }

    [Fact]
    public void Several_selects_in_one_call_are_answered_in_order()
    {
        var r = Ask(Tools(), "SELECT COUNT(*) FROM kien; SELECT 'a;b' x; SELECT COUNT(*) FROM da_xoa;")["ket_qua"]!.AsArray();
        Assert.Equal(new[] { "4", "a;b", "1" }, r.Select(x => x!["dong"]![0]![0]!.ToString()));
    }

    [Fact]
    public void Column_totals_are_computed_so_the_model_never_adds_in_its_head()
    {
        var r = Ask(Tools(), "SELECT nhom, COUNT(*) c FROM kien GROUP BY 1");
        Assert.Equal("{\"c\":4}", r["cong_cot"]!.ToJsonString());
        Assert.Null(Ask(Tools(), "SELECT id, tien FROM kien LIMIT 2")["cong_cot"]);   // danh sách bị cắt: không cộng nửa vời
    }

    [Fact]
    public void Runaway_query_is_stopped()
    {
        var sw = Stopwatch.StartNew();
        Assert.Contains("quá lâu", (string)Ask(Tools(), "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM c) SELECT SUM(x) FROM c")["error"]!);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void Limit_reports_the_real_total_and_rows_are_clickable()
    {
        var t = Tools();
        var r = t.Execute("tra_cuu", """{"sql":"SELECT ma_van_don FROM kien ORDER BY id LIMIT 2"}""");
        Assert.Equal(4, JsonNode.Parse(r.Json)!["tong_dong"]!.GetValue<int>());
        Assert.Equal(new[] { "1", "2" }, r.Refs.Select(x => x.Id));
        Assert.NotNull(t.TryGetOrder("1"));
    }

    [Fact]
    public void Wide_rows_carry_names_and_skip_blanks_so_the_model_cannot_misalign_columns()
    {
        var row = (JsonObject)Ask(Tools(), "SELECT * FROM kien WHERE id='1'")["dong"]![0]!;
        Assert.Equal("goi1", (string?)row["người đóng gói"]);
        Assert.Equal("có", (string?)row["hủy sau đóng gói"]);
        Assert.False(row.ContainsKey("lúc sàn hoàn tiền"));
        Assert.False(row.ContainsKey("lưu trữ"));
        Assert.Equal("Áo Polo STRIPES, màu Đen, size L, mua 1, hoàn 1", (string?)row["sản phẩm trong kiện"]);
    }

    [Theory]
    [InlineData("Viettel Post đang còn bao nhiêu kiện chưa về?")]
    [InlineData("hôm qua và hôm nay nhận bao nhiêu kiện theo từng sàn")]
    public void Quick_answer_steps_aside_when_the_question_has_its_own_condition(string q) => Assert.Null(AiQuickAnswers.TryAnswer(q, Tools()));

    [Theory]
    [InlineData("THẤT THOÁT | Đổi ý / Không còn nhu cầu", "Đổi ý")]
    [InlineData("Hàng không đúng mô tả", "Khác mô tả")]
    [InlineData("Giao gói hàng thất bại", "Giao thất bại")]
    [InlineData("THẤT THOÁT (Trạng thái Salework)", "")]
    [InlineData("Đơn đổi hàng Viettel Post · Giao thành công · 25/12/2026", "")]
    [InlineData("Khách gửi trả thành nhiều kiện, đây là kiện riêng", "")]
    [InlineData("Sai thông tin đơn", "Sai thông tin đơn")]
    public void Reasons_with_the_same_meaning_are_grouped(string note, string expected) => Assert.Equal(expected, AiDatabase.Reason(note));

    [Theory]
    [InlineData("**4 đơn** nghi thất lạc (`nghi_that_lac=1`), mã `2612ABC`.", "**4 đơn** nghi thất lạc, mã `2612ABC`.")]
    [InlineData("Dữ liệu theo `ngay_nhan` của kiện.", "Dữ liệu theo ngày nhận của kiện.")]
    [InlineData("Sàn đã hoàn tiền (san_hoan_tien_luc = 1)", "Sàn đã hoàn tiền")]
    [InlineData("theo han_khieu_nai, người gói ten_nhan_vien", "theo hạn khiếu nại, người gói ten_nhan_vien")]
    [InlineData("đa số là đơn **hủy** (`nhom='hủy'`)", "đa số là đơn **hủy**")]
    public void Answer_text_hides_column_names_but_keeps_order_codes(string raw, string shown) => Assert.Equal(shown, AiChatService.HideColumnNames(raw));

    [Theory]
    [InlineData("khieu_nai", "2 ngày")]
    [InlineData("khiếu nại bấm vào đâu", "Chép nội dung khiếu nại")]
    [InlineData("đơn hủy sau đóng gói", "Hủy sau đóng gói")]
    [InlineData("hết lượt đọc cloud", "07:00")]
    public void Guide_describes_the_app_as_it_is_now(string topic, string expected) =>
        Assert.Contains(expected, (string)JsonNode.Parse(Tools().Execute("app_guide", new JsonObject { ["topic"] = topic }.ToJsonString()).Json)!["matches"]![0]!["guide"]!);

    [Fact]
    public void Shared_rules_match_the_phone()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "ios-app"))) dir = dir.Parent;
        if (dir is null) return;
        var swift = File.ReadAllText(Path.Combine(dir.FullName, "ios-app", "ScannerCore", "Sources", "ScannerCore", "AIShared.g.swift"));
        string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
        Assert.Contains(Esc(AiShared.Rules), swift);
        Assert.All(AiShared.Guide, g => Assert.Contains(Esc(g.Text), swift));
    }
}
