using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Tests.Crm;
using static XFlow.Crm.Tests.Ai.ScriptedAiChatClient;

namespace XFlow.Crm.Tests.Ai;

/// <summary>AI knowledge sources registry (ai.KnowledgeSources) and the search_kb grounding search that uses it.</summary>
public class AiKnowledgeSourceTests : IClassFixture<AiFactory>, IAsyncLifetime
{
    private readonly AiFactory _f;
    public AiKnowledgeSourceTests(AiFactory f) => _f = f;
    public Task InitializeAsync() { _f.Ai.Reset(); return Task.CompletedTask; }
    public Task DisposeAsync() => Task.CompletedTask;

    private static string U() => Guid.NewGuid().ToString("N")[..8];
    // tool results keep the column names of the SQL rows (the model reads them); the REST API camel-cases them
    private static long Ci(JsonElement e, string name) => e.EnumerateObject().Single(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value.GetInt64();
    private const string Base = "/api/v1/ai/knowledge-sources";

    private static object Source(string type, string name, string? url = null, string? docType = null, string? kbTag = null, string? productLine = null,
        bool publishedOnly = true, string? keywords = null, string[]? agentTypes = null, bool isEnabled = true, string? rowVersion = null) =>
        new { sourceType = type, name, url, docType, kbTag, productLine, publishedOnly, keywords, agentTypes, isEnabled, rowVersion, description = (string?)null };

    [Fact]
    public async Task Sources_are_managed_with_validation_concurrency_audit_and_permission()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync(Base)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.PostAsJsonAsync(Base, Source("URL", "x", url: "https://docs.example.com", keywords: "x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var seeded = (await admin.GetJson(Base)).EnumerateArray().ToList();
        seeded.Should().Contain(s => s.Str("sourceType") == "KB_ARTICLES").And.Contain(s => s.Str("sourceType") == "PROJECT_DOCUMENTS" && s.Str("docType") == "USER_GUIDE");

        async Task<JsonElement> Invalid(object body)
        {
            var res = await admin.PostAsJsonAsync(Base, body);
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest, await res.Content.ReadAsStringAsync());
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        }
        (await Invalid(Source("URL", "Docs", url: "ftp://docs.example.com", keywords: "a"))).TryGetProperty("url", out _).Should().BeTrue();
        (await Invalid(Source("URL", "Docs", url: "http://localhost/admin", keywords: "a"))).TryGetProperty("url", out _).Should().BeTrue();
        (await Invalid(Source("URL", "Docs", url: "https://docs.example.com"))).TryGetProperty("keywords", out _).Should().BeTrue();
        (await Invalid(Source("URL", "Docs", url: "https://docs.example.com", keywords: "a", productLine: "HRONLINE"))).TryGetProperty("productLine", out _).Should().BeTrue();
        (await Invalid(Source("PROJECT_DOCUMENTS", "Docs"))).TryGetProperty("docType", out _).Should().BeTrue();
        (await Invalid(Source("KB_ARTICLES", "", agentTypes: new[] { "ROBOT" }))).EnumerateObject().Select(p => p.Name).Should().Contain(new[] { "name", "agentTypes" });
        (await Invalid(Source("WIKI", "Docs"))).TryGetProperty("sourceType", out _).Should().BeTrue();

        var name = "Tài liệu HrOnline " + U();
        var created = await admin.PostJson(Base, Source("URL", name, url: "https://docs.hronline.vn/cham-cong", keywords: "chấm công, ca làm việc",
            agentTypes: new[] { "support", "PROJECT" }), 201);
        var id = created.Id();
        created.Str("agentTypes").Should().Be("SUPPORT,PROJECT");
        created.GetProperty("isEnabled").GetBoolean().Should().BeTrue();

        var disabled = await admin.PutJson($"{Base}/{id}", Source("URL", name, url: "https://docs.hronline.vn/cham-cong", keywords: "chấm công, ca làm việc",
            agentTypes: new[] { "SUPPORT", "PROJECT" }, isEnabled: false, rowVersion: created.Str("rowVersion")));
        disabled.GetProperty("isEnabled").GetBoolean().Should().BeFalse();
        // stale row version
        (await admin.PutAsJsonAsync($"{Base}/{id}", Source("URL", name + " 2", url: "https://docs.hronline.vn/x", keywords: "x", rowVersion: created.Str("rowVersion"))))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        // the type of a source is fixed
        (await admin.PutAsJsonAsync($"{Base}/{id}", Source("KB_ARTICLES", name, rowVersion: disabled.Str("rowVersion")))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await admin.DeleteAsync($"{Base}/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.GetAsync($"{Base}/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.GetJson(Base)).EnumerateArray().Should().NotContain(s => s.Id("id") == id);

        await using var c = await _f.OpenAsync();
        (await c.QueryAsync<string>("SELECT Action FROM core.AuditLogs WHERE EntityType='AI_KNOWLEDGE_SOURCE' AND EntityId=@id ORDER BY Id", new { id }))
            .Should().Equal("ai.knowledge_source.created", "ai.knowledge_source.disabled", "ai.knowledge_source.deleted");
    }

    [Fact]
    public async Task Search_kb_uses_only_enabled_sources_for_the_agent_and_respects_project_access()
    {
        var (adminId, admin) = await _f.LoginAsAsync("ADMIN");
        var tag = "kx" + U();
        var published = (await admin.PostJson("/api/v1/kb", new { title = $"Cách cấu hình {tag} ca đêm", body = "Vào Cài đặt > Ca làm việc", productLine = "HRONLINE", tags = $"chamcong,{tag}", isPublic = true, status = "PUBLISHED" })).Id();
        var draft = (await admin.PostJson("/api/v1/kb", new { title = $"Nháp {tag}", body = "chưa duyệt", productLine = "HRONLINE", tags = tag, isPublic = false, status = "DRAFT" })).Id();

        // default KB source: published articles only
        var r = await admin.GetJson($"{Base}/search?query={tag}&agentType=SUPPORT");
        r.GetProperty("articles").EnumerateArray().Select(a => a.Id("id")).Should().Equal(published);
        r.GetProperty("records").EnumerateArray().Should().Contain(x => x.Str("entityType") == "KB_ARTICLE" && x.Id("id") == published);

        // project user guides: registered but disabled by default
        var (pm1Id, pm1) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var (_, pm2) = await _f.LoginAsAsync("PROJECT_MANAGER");
        var customerId = (await admin.PostJson("/api/v1/customers", new { name = "Công ty Tri thức " + U(), phone = "09" + Random.Shared.Next(10000000, 99999999) }, 201)).Id();
        var projectId = (await admin.PostJson("/api/v1/projects", new { name = "Triển khai " + tag, customerId, productLine = "HRONLINE", projectManagerId = pm1Id }, 201))
            .GetProperty("project").Id();
        var form = new MultipartFormDataContent { { new StringContent("USER_GUIDE"), "docType" }, { new StringContent($"Hướng dẫn {tag} cho người dùng"), "title" } };
        var file = new ByteArrayContent("Hướng dẫn sử dụng"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "huong-dan.txt");
        (await pm1.PostAsync($"/api/v1/projects/{projectId}/documents", form)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.GetJson($"{Base}/search?query={tag}&agentType=PROJECT")).GetProperty("documents").GetArrayLength().Should().Be(0);

        var sources = (await admin.GetJson(Base)).EnumerateArray().ToList();
        var guides = sources.Single(s => s.Str("sourceType") == "PROJECT_DOCUMENTS" && s.Str("docType") == "USER_GUIDE");
        await admin.PutJson($"{Base}/{guides.Id()}", Source("PROJECT_DOCUMENTS", guides.Str("name"), docType: "USER_GUIDE", isEnabled: true, rowVersion: guides.Str("rowVersion")));
        // an approved documentation page only for the SUPPORT agent
        await admin.PostJson(Base, Source("URL", $"Trang trợ giúp {tag}", url: $"https://help.hronline.vn/{tag}", keywords: $"{tag} ca đêm", agentTypes: new[] { "SUPPORT" }), 201);

        r = await admin.GetJson($"{Base}/search?query={tag}&agentType=PROJECT");
        r.GetProperty("documents").EnumerateArray().Should().ContainSingle(d => d.Id("projectId") == projectId && d.Str("docType") == "USER_GUIDE");
        r.GetProperty("links").GetArrayLength().Should().Be(0, "the URL source is restricted to the SUPPORT agent");
        r = await admin.GetJson($"{Base}/search?query={tag}&agentType=SUPPORT");
        r.GetProperty("links").EnumerateArray().Should().ContainSingle(l => l.Str("url") == $"https://help.hronline.vn/{tag}");

        // through the agent: the project manager of the project finds the guide, another project manager does not
        async Task<string> AskAsync(HttpClient c)
        {
            string? seen = null;
            _f.Ai.Enqueue(ToolUse(("search_kb", new { query = tag })));
            _f.Ai.Enqueue(req => { seen = ResultText(ToolResults(req)[0]); return Answer("ok"); });
            var conv = (await c.PostJson("/api/v1/ai/conversations", new { agentType = AgentTypes.Project, title = "kb" }, 201)).GetProperty("conversation").Id("id");
            await c.PostJson($"/api/v1/ai/conversations/{conv}/messages", new { message = "Hướng dẫn?" });
            return seen!;
        }
        var own = JsonDocument.Parse(await AskAsync(pm1)).RootElement;
        own.GetProperty("documents").EnumerateArray().Should().ContainSingle(d => Ci(d, "projectId") == projectId);
        own.GetProperty("articles").EnumerateArray().Select(a => Ci(a, "id")).Should().Equal(published);
        var other = JsonDocument.Parse(await AskAsync(pm2)).RootElement;
        other.GetProperty("documents").GetArrayLength().Should().Be(0, "pm2 is neither manager nor member of the project");

        // nothing enabled for an agent: the tool says so instead of searching everything
        foreach (var s in (await admin.GetJson(Base)).EnumerateArray().Where(s => s.GetProperty("isEnabled").GetBoolean()))
            await admin.PutJson($"{Base}/{s.Id()}", new
            {
                sourceType = s.Str("sourceType"), name = s.Str("name"), url = s.GetProperty("url").GetString(), docType = s.GetProperty("docType").GetString(),
                kbTag = s.GetProperty("kbTag").GetString(), productLine = s.GetProperty("productLine").GetString(), publishedOnly = s.GetProperty("publishedOnly").GetBoolean(),
                keywords = s.GetProperty("keywords").GetString(), agentTypes = s.GetProperty("agentTypeList").EnumerateArray().Select(x => x.GetString()).ToArray(),
                isEnabled = false, rowVersion = s.Str("rowVersion"), description = s.GetProperty("description").GetString(),
            });
        var none = JsonDocument.Parse(await AskAsync(pm1)).RootElement;
        none.GetProperty("count").GetInt32().Should().Be(0);
        none.GetProperty("message").GetString().Should().Contain("No knowledge source");
        _ = draft;
    }
}
