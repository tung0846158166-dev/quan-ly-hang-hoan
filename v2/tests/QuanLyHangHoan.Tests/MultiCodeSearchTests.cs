using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests;

public sealed class MultiCodeSearchTests
{
    [Fact]
    public void Only_code_like_groups_become_multi_search()
    {
        Assert.Equal(["SPXDEMO001", "SPXDEMO002", "SPXDEMO003"], MultiCodeQuery.Split("SPXDEMO001 SPXDEMO002,SPXDEMO003\nspxdemo001"));
        Assert.Null(MultiCodeQuery.Split("áo thun đen"));
        Assert.Null(MultiCodeQuery.Split("SPXDEMO001"));
    }

    [Fact]
    public void Global_search_returns_every_typed_code_and_reports_missing()
    {
        var orders = new List<Order>
        {
            new() { Id = "1", OrderId = "DEMOORD01", Track = "SPXDEMO001", Platform = "Shopee" },
            new() { Id = "2", OrderId = "DEMOORD02", Track = "SPXDEMO002", Platform = "Shopee" },
            new() { Id = "3", OrderId = "DEMOORD03", Track = "SPXDEMO003", Platform = "Shopee" },
        };
        var r = GlobalSearchService.Search("SPXDEMO003 SPXDEMO001 SPXDEMO999", orders, [], []);
        Assert.Equal(["3", "1"], r.Items.Select(i => i.Source.Id));
        Assert.Contains("SPXDEMO999", r.OverflowMessage);
    }
}
