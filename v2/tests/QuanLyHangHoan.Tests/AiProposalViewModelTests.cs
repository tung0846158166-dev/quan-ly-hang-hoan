using System.IO;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;

namespace QuanLyHangHoan.Tests;

public sealed class AiProposalViewModelTests
{
    private sealed class FakeChat(AiProposal p) : IAiChat
    {
        public Task<AiAnswer> AskAsync(string question, CancellationToken ct = default) => Task.FromResult(new AiAnswer("Đề xuất nhận.", Array.Empty<AiOrderRef>(), Array.Empty<string>()));
        public void Reset() { }
        public Order? TryGetOrder(string id) => null;
        public IReadOnlyList<AiProposal> TakeProposals() => new[] { p };
    }

    private static (AiChatViewModel Vm, List<string> Received) Make(bool withAction = true)
    {
        var received = new List<string>();
        var p = new AiProposal("p1", "receive", "VN111", "Nhận kiện VN111");
        var store = new AiSettingsStore(Path.Combine(Path.GetTempPath(), "qlhh-ai-" + Guid.NewGuid().ToString("N")));
        store.SaveKey("k");
        var vm = new AiChatViewModel(store, () => Array.Empty<StoredOrder>(), () => new DateTime(2026, 12, 24, 10, 0, 0), _ => { },
            chatFactory: _ => new FakeChat(p),
            receiveAction: withAction ? code => { received.Add(code); return Task.FromResult("✅ Đã nhận " + code); } : null);
        return (vm, received);
    }

    [Fact]
    public async Task Proposal_does_nothing_until_confirmed_and_confirm_runs_the_receive_path_once()
    {
        var (vm, received) = Make();
        vm.Input = "nhận giúp VN111";
        await vm.SendCommand.ExecuteAsync(null);
        var p = Assert.Single(vm.Proposals);
        Assert.True(vm.HasProposals);
        Assert.Empty(received);                       // chưa xác nhận -> chưa ghi
        await vm.ConfirmProposalCommand.ExecuteAsync(p);
        Assert.Equal(new[] { "VN111" }, received);
        Assert.Empty(vm.Proposals);
        await vm.ConfirmProposalCommand.ExecuteAsync(p);   // bấm lại: không nhận lần hai
        Assert.Single(received);
        Assert.Contains(vm.Messages, m => m.Text.Contains("Đã nhận VN111"));
    }

    [Fact]
    public async Task Reject_removes_the_proposal_without_receiving()
    {
        var (vm, received) = Make();
        vm.Input = "nhận giúp VN111";
        await vm.SendCommand.ExecuteAsync(null);
        vm.RejectProposalCommand.Execute(vm.Proposals[0]);
        Assert.Empty(vm.Proposals);
        Assert.Empty(received);
    }
}
