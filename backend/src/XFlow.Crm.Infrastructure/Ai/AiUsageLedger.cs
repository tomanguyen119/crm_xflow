using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Ai;

/// <summary>
/// Token usage of model calls made outside agent conversations (ai_generate workflow node, provider test),
/// and the organisation-wide daily usage that the org budget (<c>dailyTokenBudgetOrg</c>) is checked against.
/// </summary>
public sealed class AiUsageLedger
{
    public const string SourceWorkflow = "WORKFLOW";
    public const string SourceProviderTest = "PROVIDER_TEST";

    private readonly IDbConnectionFactory _db;
    private readonly AgentPolicyStore _policy;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly ILogger<AiUsageLedger> _log;

    public AiUsageLedger(IDbConnectionFactory db, AgentPolicyStore policy, ICurrentUser user, IClock clock, ILogger<AiUsageLedger> log)
    {
        _db = db; _policy = policy; _user = user; _clock = clock; _log = log;
    }

    /// <summary>SQL fragment: today's ledger tokens (added to the ai.Messages sum for the org total). Parameter @today.</summary>
    internal const string LedgerTodaySql =
        "(SELECT ISNULL(SUM(CAST(InputTokens AS BIGINT) + OutputTokens), 0) FROM ai.UsageLedger WHERE CreatedAt >= @today)";

    public static async Task<long> OrgUsedTodayAsync(SqlConnection c, DateTime today, CancellationToken ct) =>
        await c.ExecuteScalarAsync<long>(new CommandDefinition($@"
SELECT (SELECT ISNULL(SUM(CAST(InputTokens AS BIGINT) + OutputTokens + CacheReadTokens + CacheWriteTokens), 0) FROM ai.Messages WHERE CreatedAt >= @today)
     + {LedgerTodaySql}", new { today }, cancellationToken: ct));

    /// <summary>Null when the call may proceed; otherwise the reason the organisation budget blocks it.</summary>
    public async Task<string?> OrgBudgetBlockReasonAsync(CancellationToken ct)
    {
        var policy = await _policy.GetAsync(ct);
        if (policy.DailyTokenBudgetOrg <= 0) return null;
        await using var c = await _db.OpenAsync(ct);
        var used = await OrgUsedTodayAsync(c, _clock.UtcNow.Date, ct);
        return used >= policy.DailyTokenBudgetOrg
            ? $"The organisation's daily AI token budget ({policy.DailyTokenBudgetOrg:N0} tokens) is used up. It resets at 00:00 UTC."
            : null;
    }

    public async Task RecordAsync(string source, string? model, int? inputTokens, int? outputTokens, string? refType, long? refId, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO ai.UsageLedger (Source, UserId, Model, InputTokens, OutputTokens, RefType, RefId, CreatedAt)
VALUES (@source, @userId, @model, @inp, @outp, @refType, @refId, @now)",
            new { source, userId = _user.UserId, model = model is { Length: > 100 } ? model[..100] : model, inp = Math.Max(0, inputTokens ?? 0),
                  outp = Math.Max(0, outputTokens ?? 0), refType, refId, now = _clock.UtcNow }, cancellationToken: ct));
        _log.LogInformation("AI usage {Source} {Model}: {In} in / {Out} out tokens ({RefType} {RefId})", source, model, inputTokens, outputTokens, refType, refId);
    }
}
