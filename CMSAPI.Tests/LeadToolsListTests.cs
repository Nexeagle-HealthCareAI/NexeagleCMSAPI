#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using CMSAPI.Application.Services;
using CMSAPI.Application.Models;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using Microsoft.EntityFrameworkCore;
using Xunit;

// The connector's tools/list must build for the Leads tools, and no name may clash with another area's tool.
public class LeadToolsListTests
{
    [Fact]
    public void Lead_tools_list_builds_for_marketing_and_names_are_unique()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var tools = new LeadTools(new LeadFunnelService(db), new LeadReportsService(db), new MetaOutcomesService(db, null!));
        var user = new ConnectedUser { ConnectionId = Guid.NewGuid(), UserId = Guid.NewGuid(), FullName = "T", Permissions = new HashSet<string> { "work.claude", "marketing.view", "marketing.manage" } };
        var list = tools.List(user).ToList();
        var names = list.Select(t => t.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var n in new[] { "lead", "lead_stage", "lead_next", "lead_link", "lead_who", "lead_log", "lead_funnel", "lead_channels", "leads_board", "lead_asked", "lead_ads_results" })
            Assert.Contains(n, names);
        foreach (var t in list) Assert.NotNull(System.Text.Json.Nodes.JsonNode.Parse(t.InputSchema.ToJsonString()));
        Assert.All(names, n => Assert.True(tools.Handles(n)));
    }
}
