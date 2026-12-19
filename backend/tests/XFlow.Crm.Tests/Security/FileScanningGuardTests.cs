using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Security;

/// <summary>ClamAV must not be silently disabled in Production.</summary>
public class FileScanningGuardTests
{
    private sealed class ProductionFactory : CrmApiFactory
    {
        private readonly bool _allowUnscanned;
        public ProductionFactory(bool allowUnscanned) => _allowUnscanned = allowUnscanned;

        protected override IDictionary<string, string?> ExtraSettings => _allowUnscanned
            ? new Dictionary<string, string?> { ["Storage:AllowUnscannedUploads"] = "true" }
            : new Dictionary<string, string?>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseEnvironment("Production");
        }
    }

    [Fact]
    public async Task Production_without_ClamAV_fails_fast_with_a_clear_message()
    {
        var f = new ProductionFactory(allowUnscanned: false);
        try
        {
            var start = () => f.CreateClient();
            start.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("Storage:ClamAv:Host").And.Contain("Storage:AllowUnscannedUploads");
        }
        finally { await ((IAsyncLifetime)f).DisposeAsync(); }
    }

    [Fact]
    public async Task Production_with_explicit_opt_out_starts_and_reports_degraded()
    {
        var f = new ProductionFactory(allowUnscanned: true);
        try
        {
            var res = await f.CreateClient().GetAsync("/health");
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
            body.GetProperty("status").GetString().Should().Be("Degraded");
            var check = body.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "file-scanning");
            check.GetProperty("status").GetString().Should().Be("Degraded");
            check.GetProperty("description").GetString().Should().Contain("not virus-scanned");
        }
        finally { await ((IAsyncLifetime)f).DisposeAsync(); }
    }
}
