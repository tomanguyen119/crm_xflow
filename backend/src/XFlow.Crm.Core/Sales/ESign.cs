namespace XFlow.Crm.Core.Sales;

public sealed record ESignSigner(string FullName, string Email, string? Phone, string Role);

public sealed record ESignRequest(long ContractId, string ContractCode, string Title, byte[] Document, string FileName,
    IReadOnlyList<ESignSigner> Signers, string? CallbackUrl);

public sealed record ESignEnvelope(string Provider, string DocumentId, string Status, string? SigningUrl);

public sealed record ESignDocumentStatus(string Provider, string DocumentId, string Status, DateTime? SignedAt);

/// <summary>
/// Electronic contract (eContract / digital signature) provider. A real provider (VNPT eContract, Viettel CA, FPT.eSign, ...)
/// is plugged in by registering an implementation; until then the module uses a provider that reports "not configured".
/// </summary>
public interface IESignProvider
{
    /// <summary>Provider code stored in sales.Contracts.ESignProvider, or null when no provider is configured.</summary>
    string? Code { get; }
    bool IsConfigured { get; }
    Task<ESignEnvelope> SendForSignatureAsync(ESignRequest request, CancellationToken ct = default);
    Task<ESignDocumentStatus> GetStatusAsync(string documentId, CancellationToken ct = default);
}
