using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Identity;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Sales;

// ------------------------------ DTOs ------------------------------
public sealed record ESignSignerInput(string? FullName, string? Email, string? Phone, string? Role);
public sealed record SendForSignatureRequest(long? FileId, List<ESignSignerInput>? Signers);

/// <summary>What the e-signature screen needs to know about the installation (never contains secrets).</summary>
public sealed record ESignSetupDto(bool Configured, string? Provider, bool CallbackConfigured, string CallbackPath, IReadOnlyList<string> RequiredSettings);

public sealed class ESignRequestDto
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public string Provider { get; set; } = "";
    public string DocumentId { get; set; } = "";
    public long? FileId { get; set; }
    public string FileName { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string SignersJson { get; set; } = "[]";
    public IReadOnlyList<ESignSigner> Signers => JsonSerializer.Deserialize<List<ESignSigner>>(SignersJson, SalesJson.Options) ?? new List<ESignSigner>();
    public string? SigningUrl { get; set; }
    public string Status { get; set; } = "";
    public DateTime? SignedAt { get; set; }
    public string? LastError { get; set; }
    public DateTime? LastCheckedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime RequestedAt { get; set; }
    public long? RequestedBy { get; set; }
    public string? RequestedByName { get; set; }
}

internal static class SalesJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

public interface IContractESignService
{
    ESignSetupDto GetSetup();
    Task<IReadOnlyList<ESignRequestDto>> ListAsync(long contractId, CancellationToken ct = default);
    Task<ESignRequestDto> SendAsync(long contractId, SendForSignatureRequest r, CancellationToken ct = default);
    Task<ESignRequestDto> RefreshAsync(long contractId, long requestId, CancellationToken ct = default);
    /// <summary>Provider notification (integration actor): re-reads the status from the provider; the callback body is never trusted.</summary>
    Task<ESignRequestDto?> HandleCallbackAsync(string? documentId, CancellationToken ct = default);
}

/// <summary>
/// Contract e-signature through the registered <see cref="IESignProvider"/>: sends a scanned contract file (attached to the contract) to the
/// provider, keeps one request row per envelope, updates its status from the provider (manual refresh or signed callback) and, when the
/// provider reports SIGNED, signs the contract through <see cref="IContractService.SignAsync"/> (same rules, events and CRM side effects as a
/// manual signature). Without a configured provider every action answers 422 <c>esign_not_configured</c>: nothing is ever simulated.
/// </summary>
public sealed class ContractESignService : IContractESignService
{
    public const string CallbackPath = "/api/integration/v1/esign/callback";
    /// <summary>Settings an eContract provider adapter needs (documented; the adapter reads them from configuration / provider settings).</summary>
    public static readonly string[] RequiredSettings =
    {
        "ESign:Provider – provider code (VNPT eContract, Viettel CA/MySign, FPT.eSign, ...)",
        "ESign:ApiBaseUrl – provider API endpoint",
        "ESign:ClientId / ESign:ClientSecret (or API key) – credentials issued by the provider",
        "ESign:AccountCode – the company's account / agency code at the provider",
        "Company signing certificate (HSM / remote signing) registered with the provider",
        "ESign:CallbackSecret – HMAC secret for status callbacks (X-Timestamp / X-Signature)",
    };

    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly IContractService _contracts;
    private readonly IESignProvider _provider;
    private readonly FileService _files;
    private readonly SalesOptions _options;
    private readonly MessagingOptions _messaging;
    private readonly INotificationWriter? _notifier;
    private readonly ILogger<ContractESignService> _log;

    public ContractESignService(IDbConnectionFactory db, IAuditWriter audit, IEventPublisher events, ICurrentUser user, IClock clock,
        IContractService contracts, IESignProvider provider, FileService files, SalesOptions options, MessagingOptions messaging,
        ILogger<ContractESignService> log, INotificationWriter? notifier = null)
    {
        _db = db; _audit = audit; _events = events; _user = user; _clock = clock; _contracts = contracts; _provider = provider; _files = files;
        _options = options; _messaging = messaging; _log = log; _notifier = notifier;
    }

    public ESignSetupDto GetSetup() =>
        new(_provider.IsConfigured, _provider.Code, !string.IsNullOrWhiteSpace(_options.ESignCallbackSecret), CallbackPath, RequiredSettings);

    private void EnsureConfigured()
    {
        if (!_provider.IsConfigured)
            throw new BusinessRuleException("esign_not_configured", "No electronic signature (eContract) provider is configured.");
    }

    private const string Columns = @"r.Id, r.ContractId, r.Provider, r.DocumentId, r.FileId, r.FileName, r.SignersJson, r.SigningUrl, r.Status, r.SignedAt, r.LastError,
r.LastCheckedAt, r.CompletedAt, r.RequestedAt, r.RequestedBy, u.FullName AS RequestedByName";
    private const string From = "sales.ContractESignRequests r LEFT JOIN sec.Users u ON u.Id = r.RequestedBy";

    public async Task<IReadOnlyList<ESignRequestDto>> ListAsync(long contractId, CancellationToken ct = default)
    {
        var c = await _contracts.GetAsync(contractId, ct); // data scope
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<ESignRequestDto>(new CommandDefinition($"SELECT {Columns} FROM {From} WHERE r.ContractId=@Id ORDER BY r.Id DESC",
            new { c.Id }, cancellationToken: ct))).ToList();
    }

    private static List<ESignSigner> ValidateSigners(List<ESignSignerInput>? signers)
    {
        var v = new Validator();
        var list = signers ?? new List<ESignSignerInput>();
        v.When(list.Count == 0, "signers", "At least one signer is required.").When(list.Count > 10, "signers", "At most 10 signers.");
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            v.Required($"signers[{i}].fullName", s.FullName, 200).Required($"signers[{i}].email", s.Email, 256).Max($"signers[{i}].phone", s.Phone, 30)
             .OneOf($"signers[{i}].role", s.Role, ESignSignerRoles.All)
             .When(s.Email is not null && Core.Messaging.RecipientNormalizer.NormalizeEmail(s.Email) is null, $"signers[{i}].email", "email is not valid.");
        }
        v.When(list.Count > 0 && !list.Any(s => s.Role == ESignSignerRoles.Customer), "signers", "At least one CUSTOMER signer is required.")
         .When(list.Count > 0 && !list.Any(s => s.Role == ESignSignerRoles.Company), "signers", "At least one COMPANY signer is required.");
        v.ThrowIfInvalid();
        return list.Select(s => new ESignSigner(s.FullName!.Trim(), s.Email!.Trim(), string.IsNullOrWhiteSpace(s.Phone) ? null : s.Phone.Trim(), s.Role!)).ToList();
    }

    public async Task<ESignRequestDto> SendAsync(long contractId, SendForSignatureRequest r, CancellationToken ct = default)
    {
        EnsureConfigured();
        new Validator().When(r.FileId is null or <= 0, "fileId", "Choose the contract document (a PDF attached to the contract).").ThrowIfInvalid();
        var signers = ValidateSigners(r.Signers);
        var c = await _contracts.GetAsync(contractId, ct); // data scope
        if (c.Status != ContractStatuses.PendingSignature)
            throw new BusinessRuleException("invalid_status_transition", "Only contracts pending signature can be sent for e-signature.");
        var file = await _files.GetAsync(r.FileId!.Value, ct); // file authorisation
        if (file.EntityType != SalesEntityTypes.Contract || file.EntityId != c.Id)
            throw ValidationException.For("fileId", "The document must be a file attached to this contract.");
        if (!file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            throw ValidationException.For("fileId", "The contract document must be a PDF.");
        if (file.ScanStatus is not ("CLEAN" or "SKIPPED"))
            throw new BusinessRuleException("file_not_clean", $"The document has not passed the virus scan (status {file.ScanStatus}).");
        await using (var conn = await _db.OpenAsync(ct))
        {
            var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sales.ContractESignRequests WHERE ContractId=@Id AND Status IN ('SENT','PARTIALLY_SIGNED')", new { c.Id }, cancellationToken: ct));
            if (open > 0) throw new BusinessRuleException("esign_request_open", "This contract already has an e-signature request in progress.");
        }

        byte[] document;
        var download = await _files.DownloadAsync(file.Id, ct);
        await using (download.Content)
        {
            using var ms = new MemoryStream();
            await download.Content.CopyToAsync(ms, ct);
            document = ms.ToArray();
        }
        var baseUrl = _messaging.PublicBaseUrl;
        var callback = string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(_options.ESignCallbackSecret) ? null : baseUrl.TrimEnd('/') + CallbackPath;
        ESignEnvelope envelope;
        try
        {
            envelope = await _provider.SendForSignatureAsync(new ESignRequest(c.Id, c.Code, c.Title, document, file.FileName, signers, callback), ct);
        }
        catch (Exception ex) when (ex is not (AppException or OperationCanceledException))
        {
            _log.LogWarning(ex, "eContract provider {Provider} refused contract {ContractId}", _provider.Code, c.Id);
            throw new BusinessRuleException("esign_provider_error", "The e-signature provider did not accept the document. Check the provider configuration and try again.");
        }
        var status = ESignStatuses.All.Contains(envelope.Status) ? envelope.Status : ESignStatuses.Sent;

        await using var conn2 = await _db.OpenAsync(ct);
        await using var tx = await conn2.BeginTransactionAsync(ct);
        var id = await conn2.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.ContractESignRequests (ContractId, Provider, DocumentId, FileId, FileName, SignersJson, SigningUrl, Status, RequestedBy)
OUTPUT INSERTED.Id VALUES (@cid, @Provider, @DocumentId, @fileId, @fileName, @signers, @SigningUrl, @status, @userId)",
            new { cid = c.Id, envelope.Provider, envelope.DocumentId, fileId = file.Id, fileName = file.FileName,
                signers = JsonSerializer.Serialize(signers, SalesJson.Options), envelope.SigningUrl, status, userId = _user.UserId }, tx, cancellationToken: ct));
        await conn2.ExecuteAsync(new CommandDefinition(
            "UPDATE sales.Contracts SET ESignProvider=@Provider, ESignDocumentId=@DocumentId, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@cid",
            new { cid = c.Id, envelope.Provider, envelope.DocumentId, userId = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn2, tx, "CONTRACT_ESIGN_REQUESTED", SalesEntityTypes.Contract, c.Id, null,
            new { requestId = id, envelope.Provider, envelope.DocumentId, fileId = file.Id, signers = signers.Select(s => new { s.FullName, s.Email, s.Role }) }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Contract {ContractId} sent for e-signature ({Provider} {DocumentId}) by {UserId}", c.Id, envelope.Provider, envelope.DocumentId, _user.UserId);
        return await LoadAsync(conn2, id, ct);
    }

    private static async Task<ESignRequestDto> LoadAsync(IDbConnection conn, long id, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<ESignRequestDto>(new CommandDefinition($"SELECT {Columns} FROM {From} WHERE r.Id=@id", new { id }, cancellationToken: ct))
        ?? throw new NotFoundException("ESignRequest", id);

    public async Task<ESignRequestDto> RefreshAsync(long contractId, long requestId, CancellationToken ct = default)
    {
        EnsureConfigured();
        var c = await _contracts.GetAsync(contractId, ct); // data scope
        ESignRequestDto req;
        await using (var conn = await _db.OpenAsync(ct)) req = await LoadAsync(conn, requestId, ct);
        if (req.ContractId != c.Id) throw new NotFoundException("ESignRequest", requestId);
        return await ApplyProviderStatusAsync(req, "REFRESH", ct);
    }

    public async Task<ESignRequestDto?> HandleCallbackAsync(string? documentId, CancellationToken ct = default)
    {
        EnsureConfigured();
        new Validator().Required("documentId", documentId, 200).ThrowIfInvalid();
        ESignRequestDto? req;
        await using (var conn = await _db.OpenAsync(ct))
            req = await conn.QuerySingleOrDefaultAsync<ESignRequestDto>(new CommandDefinition(
                $"SELECT {Columns} FROM {From} WHERE r.Provider=@provider AND r.DocumentId=@documentId", new { provider = _provider.Code, documentId }, cancellationToken: ct));
        if (req is null) { _log.LogWarning("e-signature callback for unknown document {DocumentId}", documentId); return null; }
        return await ApplyProviderStatusAsync(req, "CALLBACK", ct);
    }

    /// <summary>Asks the provider for the envelope status and applies it (idempotent: final statuses are not changed again).</summary>
    private async Task<ESignRequestDto> ApplyProviderStatusAsync(ESignRequestDto req, string trigger, CancellationToken ct)
    {
        if (ESignStatuses.IsFinal(req.Status))
        {
            // a SIGNED envelope whose contract signing failed earlier (e.g. LOST opportunity reopened since) is completed now
            if (req.Status == ESignStatuses.Signed) await CompleteContractAsync(req, req.SignedAt, ct);
            await using var c1 = await _db.OpenAsync(ct);
            return await LoadAsync(c1, req.Id, ct);
        }
        ESignDocumentStatus remote;
        try { remote = await _provider.GetStatusAsync(req.DocumentId, ct); }
        catch (Exception ex) when (ex is not (AppException or OperationCanceledException))
        {
            _log.LogWarning(ex, "eContract provider status check failed for request {RequestId}", req.Id);
            await using var c0 = await _db.OpenAsync(ct);
            await c0.ExecuteAsync(new CommandDefinition("UPDATE sales.ContractESignRequests SET LastCheckedAt=SYSUTCDATETIME(), LastError=@err WHERE Id=@Id",
                new { req.Id, err = "Provider status check failed" }, cancellationToken: ct));
            throw new BusinessRuleException("esign_provider_error", "The e-signature provider could not be reached. Try again later.");
        }
        var known = ESignStatuses.All.Contains(remote.Status);
        var status = known ? remote.Status : req.Status;
        string? error = known ? null : $"Unknown provider status '{remote.Status}'";

        await using var conn = await _db.OpenAsync(ct);
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.ContractESignRequests SET Status=@status, SignedAt=COALESCE(@signedAt, SignedAt), LastCheckedAt=SYSUTCDATETIME(), LastError=@error,
  CompletedAt=CASE WHEN @final=1 THEN SYSUTCDATETIME() ELSE CompletedAt END
WHERE Id=@Id AND Status IN ('SENT','PARTIALLY_SIGNED')",
                new { req.Id, status, signedAt = remote.SignedAt?.ToUniversalTime(), error, final = ESignStatuses.IsFinal(status) }, tx, cancellationToken: ct));
            if (n == 0) { await tx.RollbackAsync(ct); return await LoadAsync(conn, req.Id, ct); } // concurrently finalised
            if (status != req.Status)
                await _audit.WriteAsync(conn, tx, "CONTRACT_ESIGN_STATUS", SalesEntityTypes.Contract, req.ContractId, new { req.Status },
                    new { requestId = req.Id, status, trigger, remote.SignedAt }, ct);
            if (ESignStatuses.Failures.Contains(status))
            {
                var owner = await conn.QuerySingleAsync<(string Code, long? OwnerUserId)>(new CommandDefinition(
                    "SELECT Code, OwnerUserId FROM sales.Contracts WHERE Id=@ContractId", new { req.ContractId }, tx, cancellationToken: ct));
                await _events.PublishAsync(conn, tx, new DomainEventMessage(SalesDocumentEvents.ContractESignFailed, SalesEntityTypes.Contract, req.ContractId,
                    new { contract = new { id = req.ContractId, code = owner.Code, ownerUserId = owner.OwnerUserId }, esign = new { requestId = req.Id, req.Provider, req.DocumentId, status } }), ct);
                if (_notifier is not null)
                    foreach (var uid in new[] { owner.OwnerUserId, req.RequestedBy }.Where(x => x is not null).Distinct())
                        await _notifier.NotifyAsync(conn, tx, uid!.Value, "CONTRACT_ESIGN_FAILED", $"Ký điện tử hợp đồng {owner.Code} không thành công ({status})",
                            "Bên ký đã từ chối, phong bì hết hạn hoặc bị huỷ tại nhà cung cấp. Kiểm tra và gửi ký lại.", $"/contracts/{req.ContractId}",
                            SalesEntityTypes.Contract, req.ContractId, ct);
            }
            await tx.CommitAsync(ct);
        }
        _log.LogInformation("e-signature request {RequestId} ({Trigger}): {From} -> {To}", req.Id, trigger, req.Status, status);

        if (status == ESignStatuses.Signed) await CompleteContractAsync(req, remote.SignedAt, ct);
        return await LoadAsync(conn, req.Id, ct);
    }

    /// <summary>Signs the contract (PENDING_SIGNATURE only) with the envelope's CUSTOMER / COMPANY signer names.</summary>
    private async Task CompleteContractAsync(ESignRequestDto req, DateTime? providerSignedAt, CancellationToken ct)
    {
        string? contractStatus;
        await using (var conn = await _db.OpenAsync(ct))
            contractStatus = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Status FROM sales.Contracts WHERE Id=@ContractId",
                new { req.ContractId }, cancellationToken: ct));
        if (contractStatus != ContractStatuses.PendingSignature) return;
        var signedAt = providerSignedAt?.ToUniversalTime() ?? _clock.UtcNow;
        if (signedAt > _clock.UtcNow) signedAt = _clock.UtcNow;
        string Names(string role)
        {
            var names = string.Join(", ", req.Signers.Where(s => s.Role == role).Select(s => s.FullName));
            return names.Length > 200 ? names[..200] : names;
        }
        await _contracts.SignAsync(req.ContractId, new SignContractRequest(signedAt, Names(ESignSignerRoles.Customer), Names(ESignSignerRoles.Company)), ct);
        _log.LogInformation("Contract {ContractId} signed from e-signature request {RequestId}", req.ContractId, req.Id);
    }
}
