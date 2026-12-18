using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Dapper;
using FluentAssertions;
using XFlow.Crm.Tests.Infrastructure;
using static XFlow.Crm.Tests.Identity.IdentityTestSupport;

namespace XFlow.Crm.Tests.Identity;

internal static class FileTestSupport
{
    public static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /Type /Catalog >> endobj\ntrailer\n%%EOF\n");

    public static Task<HttpResponseMessage> Upload(this HttpClient c, string entityType, long entityId, string fileName, byte[] content,
        string contentType = "application/pdf", long? previousFileId = null, bool customerVisible = false, string? category = "DOCUMENT")
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(entityType), "entityType" },
            { new StringContent(entityId.ToString()), "entityId" },
            { new StringContent(customerVisible.ToString()), "isCustomerVisible" },
        };
        if (category is not null) form.Add(new StringContent(category), "category");
        if (previousFileId is not null) form.Add(new StringContent(previousFileId.ToString()!), "previousFileId");
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return c.PostAsync("/api/v1/files", form);
    }
}

public class FileTests : IClassFixture<FileTests.Factory>
{
    public class Factory : IdentityApiFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>(base.ExtraSettings)
        {
            ["Storage:MaxUploadMb"] = "1",
        };
    }

    private readonly Factory _f;
    public FileTests(Factory f) => _f = f;

    [Fact]
    public async Task Upload_list_download_version_and_delete()
    {
        var (ownerId, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var leadId = await _f.CreateLeadAsync(ownerId);

        var up = await owner.Upload("LEAD", leadId, "Hồ sơ năng lực.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.Created);
        var fileId = up.GetProperty("id").GetInt64();
        up.GetProperty("scanStatus").GetString().Should().Be("SKIPPED");
        up.GetProperty("versionNo").GetInt32().Should().Be(1);
        up.GetProperty("fileName").GetString().Should().Be("Hồ sơ năng lực.pdf");
        up.GetProperty("sizeBytes").GetInt64().Should().Be(FileTestSupport.Pdf.Length);
        up.GetProperty("sha256").GetString().Should().Be(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(FileTestSupport.Pdf)).ToLowerInvariant());

        var dl = await owner.GetAsync($"/api/v1/files/{fileId}/download");
        dl.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dl.Content.ReadAsByteArrayAsync()).Should().Equal(FileTestSupport.Pdf);
        dl.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        dl.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");

        // storage key is generated, never derived from the user file name
        await using (var c = await _f.OpenAsync())
        {
            var key = await c.ExecuteScalarAsync<string>("SELECT StorageKey FROM core.Files WHERE Id=@fileId", new { fileId });
            key.Should().StartWith($"lead/{leadId}/").And.EndWith(".pdf").And.NotContain("năng");
        }

        var v2 = await owner.Upload("LEAD", leadId, "Hồ sơ năng lực v2.pdf", FileTestSupport.Pdf, previousFileId: fileId).ShouldBe(HttpStatusCode.Created);
        v2.GetProperty("versionNo").GetInt32().Should().Be(2);
        await owner.Upload("LEAD", leadId, "again.pdf", FileTestSupport.Pdf, previousFileId: fileId).ShouldBe(HttpStatusCode.Conflict);

        var latest = await owner.GetAsync($"/api/v1/files?entityType=LEAD&entityId={leadId}").ShouldBe(HttpStatusCode.OK);
        latest.GetArrayLength().Should().Be(1);
        latest[0].GetProperty("versionNo").GetInt32().Should().Be(2);
        (await owner.GetAsync($"/api/v1/files?entityType=LEAD&entityId={leadId}&includeAllVersions=true").ShouldBe(HttpStatusCode.OK))
            .GetArrayLength().Should().Be(2);

        await owner.DeleteAsync($"/api/v1/files/{v2.GetProperty("id").GetInt64()}").ShouldBe(HttpStatusCode.NoContent);
        await owner.GetAsync($"/api/v1/files/{v2.GetProperty("id").GetInt64()}").ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Upload_validation()
    {
        var (ownerId, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var leadId = await _f.CreateLeadAsync(ownerId);
        await owner.Upload("LEAD", leadId, "virus.exe", new byte[] { 0x4D, 0x5A, 0x90, 0 }, "application/octet-stream").ShouldBe(HttpStatusCode.BadRequest);
        await owner.Upload("LEAD", leadId, "fake.pdf", new byte[] { 0x4D, 0x5A, 0x90, 0 }).ShouldBe(HttpStatusCode.BadRequest);
        await owner.Upload("LEAD", leadId, "page.pdf", FileTestSupport.Pdf, "text/html").ShouldBe(HttpStatusCode.BadRequest);
        await owner.Upload("UNKNOWN", leadId, "a.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.BadRequest);
        await owner.Upload("LEAD", 999999, "a.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.NotFound);
        await owner.Upload("LEAD", leadId, "empty.txt", Array.Empty<byte>(), "text/plain").ShouldBe(HttpStatusCode.BadRequest);

        var big = new byte[1024 * 1024 + 10];
        FileTestSupport.Pdf.CopyTo(big, 0);
        var tooBig = await owner.Upload("LEAD", leadId, "big.pdf", big).ShouldBe(HttpStatusCode.BadRequest);
        tooBig.GetProperty("code").GetString().Should().Be("validation_failed");

        var csv = await owner.Upload("LEAD", leadId, "../../danh sach.csv", Encoding.UTF8.GetBytes("name,phone\nA,0901\n"), "text/csv")
            .ShouldBe(HttpStatusCode.Created);
        csv.GetProperty("fileName").GetString().Should().Be("danh sach.csv");
    }

    [Fact]
    public async Task Access_follows_entity_permissions_and_data_scope()
    {
        var (ownerId, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var leadId = await _f.CreateLeadAsync(ownerId);
        var fileId = (await owner.Upload("LEAD", leadId, "a.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.Created)).GetProperty("id").GetInt64();

        var (_, otherSales) = await _f.LoginAsAsync("SALES_STAFF");      // OWN scope, not the owner
        await otherSales.GetAsync($"/api/v1/files?entityType=LEAD&entityId={leadId}").ShouldBe(HttpStatusCode.Forbidden);
        await otherSales.GetAsync($"/api/v1/files/{fileId}/download").ShouldBe(HttpStatusCode.Forbidden);
        await otherSales.Upload("LEAD", leadId, "b.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.Forbidden);

        var (_, accountant) = await _f.LoginAsAsync("ACCOUNTANT");       // no leads.view
        await accountant.GetAsync($"/api/v1/files?entityType=LEAD&entityId={leadId}").ShouldBe(HttpStatusCode.Forbidden);

        var (_, manager) = await _f.LoginAsAsync("SALES_MANAGER");       // ALL scope
        await manager.GetAsync($"/api/v1/files/{fileId}/download").ShouldBe(HttpStatusCode.OK);

        var (_, executive) = await _f.LoginAsAsync("EXECUTIVE");         // leads.view only => read but no upload/delete
        await executive.GetAsync($"/api/v1/files?entityType=LEAD&entityId={leadId}").ShouldBe(HttpStatusCode.OK);
        await executive.Upload("LEAD", leadId, "c.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.Forbidden);
        await executive.DeleteAsync($"/api/v1/files/{fileId}").ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Customer_users_only_see_visible_files_of_their_customer()
    {
        var (managerId, manager) = await _f.LoginAsAsync("SALES_MANAGER");
        var customerA = await _f.CreateCustomerAsync("Công ty A");
        var customerB = await _f.CreateCustomerAsync("Công ty B");
        var visible = (await manager.Upload("CUSTOMER", customerA, "hop-dong.pdf", FileTestSupport.Pdf, customerVisible: true)
            .ShouldBe(HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var internalFile = (await manager.Upload("CUSTOMER", customerA, "ghi-chu-noi-bo.pdf", FileTestSupport.Pdf)
            .ShouldBe(HttpStatusCode.Created)).GetProperty("id").GetInt64();
        var leadId = await _f.CreateLeadAsync(managerId);
        var leadFile = (await manager.Upload("LEAD", leadId, "lead.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.Created)).GetProperty("id").GetInt64();

        var portalA = await _f.ClientForAsync(await _f.CreateUserAsync(Email("portal-a"), roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerA));
        var portalB = await _f.ClientForAsync(await _f.CreateUserAsync(Email("portal-b"), roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerB));

        var listA = await portalA.GetAsync($"/api/v1/files?entityType=CUSTOMER&entityId={customerA}").ShouldBe(HttpStatusCode.OK);
        listA.EnumerateArray().Select(f => f.GetProperty("id").GetInt64()).Should().Equal(visible);
        await portalA.GetAsync($"/api/v1/files/{visible}/download").ShouldBe(HttpStatusCode.OK);
        await portalA.GetAsync($"/api/v1/files/{internalFile}/download").ShouldBe(HttpStatusCode.NotFound);
        await portalA.GetAsync($"/api/v1/files/{leadFile}").ShouldBe(HttpStatusCode.Forbidden);
        await portalA.Upload("CUSTOMER", customerA, "x.pdf", FileTestSupport.Pdf).ShouldBe(HttpStatusCode.Forbidden);

        await portalB.GetAsync($"/api/v1/files?entityType=CUSTOMER&entityId={customerA}").ShouldBe(HttpStatusCode.NotFound);
        await portalB.GetAsync($"/api/v1/files/{visible}/download").ShouldBe(HttpStatusCode.NotFound);
    }
}

/// <summary>Minimal clamd stand-in: reads an INSTREAM request and answers with a fixed verdict.</summary>
public sealed class FakeClamd : IDisposable
{
    private readonly TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    public int Port { get; }
    public int Scans;

    public FakeClamd()
    {
        _listener.Start();
        Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); } catch { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    var s = client.GetStream();
                    var cmd = new byte[10];
                    await s.ReadExactlyAsync(cmd);
                    using var data = new MemoryStream();
                    var len = new byte[4];
                    while (true)
                    {
                        await s.ReadExactlyAsync(len);
                        var n = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(len);
                        if (n == 0) break;
                        var chunk = new byte[n];
                        await s.ReadExactlyAsync(chunk);
                        data.Write(chunk);
                    }
                    Interlocked.Increment(ref Scans);
                    var infected = Encoding.ASCII.GetString(data.ToArray()).Contains("EICAR-STANDARD-ANTIVIRUS-TEST-FILE");
                    await s.WriteAsync(Encoding.ASCII.GetBytes(infected ? "stream: Eicar-Test-Signature FOUND\0" : "stream: OK\0"));
                }
            });
        }
    }

    public void Dispose() { _cts.Cancel(); _listener.Stop(); }
}

public class FileScanTests : IClassFixture<FileScanTests.Factory>
{
    public class Factory : IdentityApiFactory
    {
        public FakeClamd Clamd { get; } = new();
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>(base.ExtraSettings)
        {
            ["Storage:ClamAv:Host"] = "127.0.0.1",
            ["Storage:ClamAv:Port"] = Clamd.Port.ToString(),
        };
        protected override void Dispose(bool disposing) { if (disposing) Clamd.Dispose(); base.Dispose(disposing); }
    }

    private readonly Factory _f;
    public FileScanTests(Factory f) => _f = f;

    [Fact]
    public async Task Infected_files_are_flagged_and_blocked()
    {
        var (ownerId, owner) = await _f.LoginAsAsync("SALES_STAFF");
        var leadId = await _f.CreateLeadAsync(ownerId);

        var clean = await owner.Upload("LEAD", leadId, "clean.txt", Encoding.ASCII.GetBytes("xin chao"), "text/plain").ShouldBe(HttpStatusCode.Created);
        clean.GetProperty("scanStatus").GetString().Should().Be("CLEAN");
        await owner.GetAsync($"/api/v1/files/{clean.GetProperty("id").GetInt64()}/download").ShouldBe(HttpStatusCode.OK);

        var eicar = Encoding.ASCII.GetBytes(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
        var infected = await owner.Upload("LEAD", leadId, "eicar.txt", eicar, "text/plain").ShouldBe(HttpStatusCode.Created);
        infected.GetProperty("scanStatus").GetString().Should().Be("INFECTED");
        var blocked = await owner.GetAsync($"/api/v1/files/{infected.GetProperty("id").GetInt64()}/download").ShouldBe((HttpStatusCode)422);
        blocked.GetProperty("code").GetString().Should().Be("file_infected");
        _f.Clamd.Scans.Should().BeGreaterThanOrEqualTo(2);
    }
}
