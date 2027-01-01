using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;
using Xunit;

namespace QuanLyHangHoan.Tests;

/// <summary>
/// Đo trợ lý AI bằng câu hỏi thật (chỉ chạy tay): QLHH_AI_EVAL = tệp câu hỏi (mỗi dòng một câu, "||" nối câu hỏi tiếp trong cùng cuộc trò chuyện),
/// QLHH_AI_BASE = cổng AI, QLHH_AI_DB = CSDL (chỉ đọc), QLHH_AI_OUT = tệp kết quả. Không đặt biến thì bỏ qua, không gọi mạng.
/// </summary>
public class AiLiveEval
{
    [Fact]
    public async Task Ask_real_questions()
    {
        if (Environment.GetEnvironmentVariable("QLHH_AI_EVAL") is not { Length: > 0 } file) return;
        var root = Environment.GetEnvironmentVariable("QLHH_AI_BASE")!;
        var db = Environment.GetEnvironmentVariable("QLHH_AI_DB")!;
        var data = OrderRepository.Load(db);
        var eps = new List<AiEndpoint>();
        eps.AddRange(AiChatService.BuildEndpoints("groq", root + "/ai/groq", "x", AiChatService.DefaultGroqModels, ""));
        eps.AddRange(AiChatService.BuildEndpoints("nvidia", root + "/ai/nvidia", "x", AiChatService.DefaultNvidiaModels, ""));
        eps.AddRange(AiChatService.BuildEndpoints("cloudflare", root + "/ai/cloudflare", "x", AiChatService.DefaultCloudflareModels, ""));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        var lines = (await File.ReadAllLinesAsync(file)).Where(l => l.Trim().Length > 0).ToList();
        var outputs = new string[lines.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, lines.Count), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, ct) =>
        {
            var tools = new AiOrderTools(() => data, () => DateTime.Now, (n, type, text) => AuditLogReader.Read(db, n, 0, type, text));
            var svc = new AiChatService(http, eps.Skip(i % 3).Concat(eps.Take(i % 3)).ToList(), tools) { RequestTimeout = TimeSpan.FromSeconds(25) };
            var sb = new StringBuilder();
            foreach (var q in lines[i].Split("||"))
            {
                var sw = Stopwatch.StartNew();
                sb.AppendLine($"### {i + 1}. {q.Trim()}");
                try { var a = await svc.AskAsync(q.Trim(), ct); sb.AppendLine(a.Text); sb.AppendLine($"[{sw.Elapsed.TotalSeconds:0.0}s] " + string.Join(" | ", a.Trace)); }
                catch (Exception ex) { sb.AppendLine("LOI: " + ex.Message); }
            }
            outputs[i] = sb.ToString();
        });
        await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("QLHH_AI_OUT")!, string.Join("\n", outputs));
    }
}
