using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Core;

/// <summary>
/// The production server runs SQL Server 2014 (compatibility level 120). The Windows package workflow runs the whole suite on a real
/// SQL Server 2014; these tests also guard it on the newer SQL Server used by the everyday CI.
/// </summary>
public class SqlServer2014CompatibilityTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public SqlServer2014CompatibilityTests(CrmApiFactory f) => _f = f;

    // T-SQL added in SQL Server 2016 or later. Comments are stripped before matching.
    private static readonly Regex Sql2016Plus = new(
        @"\b(ISJSON|JSON_VALUE|JSON_QUERY|JSON_MODIFY|JSON_OBJECT|JSON_ARRAY|OPENJSON|FOR\s+JSON|STRING_SPLIT|STRING_AGG|STRING_ESCAPE|CONCAT_WS|TRANSLATE\s*\(|TRIM\s*\(|" +
        @"CREATE\s+OR\s+ALTER|DROP\s+(TABLE|VIEW|INDEX|PROCEDURE|PROC|FUNCTION|TRIGGER|SCHEMA|TYPE|SEQUENCE|SYNONYM)\s+IF\s+EXISTS|ADD\s+IF\s+NOT\s+EXISTS|" +
        @"AT\s+TIME\s+ZONE|DATEDIFF_BIG|COMPRESS\s*\(|DECOMPRESS\s*\(|SESSION_CONTEXT|GREATEST\s*\(|LEAST\s*\(|APPROX_COUNT_DISTINCT|DATE_BUCKET|DATETRUNC|GENERATE_SERIES|" +
        @"OPTIMIZE_FOR_SEQUENTIAL_KEY|IDENTITY_CACHE|_UTF8\b|SYSTEM_VERSIONING|MASKED\s+WITH|SECURITY\s+POLICY)",
        RegexOptions.IgnoreCase);

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "backend", "src"))) dir = dir.Parent;
        dir.Should().NotBeNull("the tests run inside the repository");
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    [Fact]
    public void Migrations_and_queries_use_no_TSQL_newer_than_SQL_Server_2014()
    {
        var hits = new List<string>();
        foreach (var f in Directory.EnumerateFiles(RepoFile("backend", "src"), "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".sql") || f.EndsWith(".cs")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var lines = File.ReadAllLines(f);
            var deferred = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (f.EndsWith(".sql"))
                {
                    // IF EXISTS (...) EXEC(N'...'): backfills of rows that only databases created on SQL Server 2016+ can have.
                    // The text is compiled only when it runs, so SQL Server 2014 never sees it.
                    if (deferred || (line.StartsWith("EXEC(N'", StringComparison.Ordinal) && lines[i - 1].StartsWith("IF EXISTS", StringComparison.Ordinal)))
                    {
                        deferred = !line.TrimEnd().EndsWith("');", StringComparison.Ordinal);
                        continue;
                    }
                    var dash = line.IndexOf("--", StringComparison.Ordinal);
                    if (dash >= 0) line = line[..dash];
                }
                else
                {
                    var t = line.TrimStart();
                    if (t.StartsWith("//")) continue;
                    // C#: only SQL text is in string literals, so look at them only (string.Trim() etc. are C#)
                    line = string.Join(" ", Regex.Matches(line, "\"(?:[^\"\\\\]|\\\\.)*\"").Select(m => m.Value));
                    if (!Regex.IsMatch(line, @"\b(SELECT|INSERT|UPDATE|DELETE|FROM|WHERE|JOIN|CREATE|ALTER|DROP|SET)\b")) continue;
                }
                var m = Sql2016Plus.Match(line);
                if (m.Success) hits.Add($"{Path.GetFileName(f)}:{i + 1}: {m.Value}");
            }
        }
        hits.Should().BeEmpty("SQL Server 2014 (the production server) does not have these");
    }

    [Fact]
    public async Task System_workflows_get_the_messaging_steps_from_migration_1121b()
    {
        _ = _f.CreateClient(); // starts the API, which applies the migrations
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SchemaVersions WHERE ScriptName=@n", new { n = MessagingWorkflowNodesScript.Name })).Should().Be(1);

        var pay = await c.QuerySingleAsync<(string Def, int Version)>("SELECT DefinitionJson, VersionNo FROM wf.Workflows WHERE Code='PAYMENT_CONFIRMED_FLOW'");
        var root = JsonDocument.Parse(pay.Def).RootElement;
        root.GetProperty("start").GetString().Should().Be("pz_c1");
        var nodes = root.GetProperty("nodes").EnumerateArray().ToDictionary(n => n.GetProperty("id").GetString()!);
        nodes.Should().ContainKeys("e1", "pz_c1", "pz_z");
        nodes["pz_c1"].GetProperty("next").GetString().Should().Be("pz_z");
        nodes["pz_c1"].GetProperty("else").GetString().Should().Be("e1", "the steps go in front of the previous start node");
        nodes["pz_z"].GetProperty("next").GetString().Should().Be("e1");
        nodes["pz_z"].GetProperty("config").GetProperty("requireMapping").GetBoolean().Should().BeFalse();
        (await c.ExecuteScalarAsync<string>("SELECT v.DefinitionJson FROM wf.WorkflowVersions v JOIN wf.Workflows w ON w.Id=v.WorkflowId WHERE w.Code='PAYMENT_CONFIRMED_FLOW' AND v.VersionNo=@v",
            new { v = pay.Version })).Should().Be(pay.Def, "the new definition is saved as a version");

        var renewal = JsonDocument.Parse(await c.ExecuteScalarAsync<string>("SELECT DefinitionJson FROM wf.Workflows WHERE Code='CONTRACT_MAINTENANCE_RENEWAL'") ?? "{}").RootElement;
        renewal.GetProperty("start").GetString().Should().Be("rn_c1");
        var rn = renewal.GetProperty("nodes").EnumerateArray().ToDictionary(n => n.GetProperty("id").GetString()!);
        rn.Should().ContainKeys("t1", "rn_c1", "rn_c2", "rn_z", "rn_c3", "rn_c4", "rn_s");
        rn["rn_c1"].GetProperty("else").GetString().Should().Be("t1");
        rn["rn_s"].GetProperty("next").GetString().Should().Be("t1");

        // running the script again changes nothing (the steps are already there)
        new MessagingWorkflowNodesScript().ProvideScript(() => c.CreateCommand()).Should().Be("SELECT 1;");
    }

    [Theory]
    [InlineData("12 Lý Thường Kiệt", null, "Phường 7", "Quận 10", "TP. Hồ Chí Minh", "Việt Nam")]
    [InlineData("  12 Lý Thường Kiệt ", "", null, "  ", "Hà Nội", null)]
    [InlineData("1 Raffles Place", "#20-01", null, null, null, "Singapore")]
    [InlineData(null, null, null, null, null, "VN")]
    [InlineData(null, null, null, null, null, null)]
    public async Task Address_formatted_in_SQL_matches_the_CSharp_format(string? line1, string? line2, string? ward, string? district, string? province, string? country)
    {
        await using var c = await _f.OpenAsync();
        var sql = await c.ExecuteScalarAsync<string>(
            $"SELECT {CustomerAddressService.FormatSql("a")} FROM (SELECT @line1 AS Line1, @line2 AS Line2, @ward AS Ward, @district AS District, @province AS Province, @country AS Country) a",
            new { line1, line2, ward, district, province, country });
        sql.Should().Be(CustomerAddressService.Format(line1, line2, ward, district, province, country));
    }
}
