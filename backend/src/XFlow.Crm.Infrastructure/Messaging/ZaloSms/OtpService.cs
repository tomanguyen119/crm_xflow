using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

public sealed record OtpSendResult(long ChallengeId, string MaskedPhone, DateTime ExpiresAt, int ResendAfterSeconds);

/// <summary>
/// One-time codes by SMS (generic: purpose + phone, optionally bound to a user). Rules: a new code at most every OtpResendSeconds,
/// OtpMaxPerPhonePerHour per phone, OtpMaxPerUserPerDay per user; a new code invalidates the previous ones; codes are 6 digits, stored as
/// HMAC only, expire after OtpLengthMinutes and allow OtpMaxAttempts tries. The code is masked in the delivery log after sending.
/// </summary>
public sealed class OtpService
{
    private readonly IDbConnectionFactory _db;
    private readonly IMessageService _messages;
    private readonly ZaloSmsKeys _keys;
    private readonly ZaloSmsOptions _opt;
    private readonly IClock _clock;
    private readonly ILogger<OtpService> _log;

    public OtpService(IDbConnectionFactory db, IMessageService messages, ZaloSmsKeys keys, ZaloSmsOptions opt, IClock clock, ILogger<OtpService> log)
    { _db = db; _messages = messages; _keys = keys; _opt = opt; _clock = clock; _log = log; }

    /// <summary>84912345678 → 091****678.</summary>
    public static string Mask(string phone)
    {
        var local = phone.StartsWith("84") ? "0" + phone[2..] : phone;
        return local.Length < 7 ? "***" : local[..3] + "****" + local[^3..];
    }

    public async Task<OtpSendResult> SendAsync(string purpose, string rawPhone, long? userId, string? ip, string language, CancellationToken ct)
    {
        if (!ZaloSmsCodes.OtpPurposes.All.Contains(purpose)) throw ValidationException.For("purpose", "Unknown OTP purpose");
        var phone = RecipientNormalizer.NormalizeVnPhone(rawPhone ?? "") ?? throw ValidationException.For("phone", "Invalid Vietnamese mobile number");
        var now = _clock.UtcNow;
        var code = OtpCodes.Generate();
        long id;
        DateTime expires = now.AddMinutes(_opt.OtpLengthMinutes);
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition("EXEC sp_getapplock @Resource=@r, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000",
                new { r = "otp:" + phone }, tx, cancellationToken: ct));
            var last = await conn.ExecuteScalarAsync<DateTime?>(new CommandDefinition(@"SELECT MAX(CreatedAt) FROM mkt.OtpChallenges
WHERE Purpose=@purpose AND (Phone=@phone OR (@userId IS NOT NULL AND UserId=@userId))", new { purpose, phone, userId }, tx, cancellationToken: ct));
            if (last is { } l && l > now.AddSeconds(-_opt.OtpResendSeconds))
                throw new BusinessRuleException("otp_rate_limited", $"Please wait {(int)Math.Ceiling((l.AddSeconds(_opt.OtpResendSeconds) - now).TotalSeconds)} seconds before requesting a new code.");
            var perPhone = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.OtpChallenges WHERE Phone=@phone AND CreatedAt > @since", new { phone, since = now.AddHours(-1) }, tx, cancellationToken: ct));
            var perUser = userId is null ? 0 : await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.OtpChallenges WHERE UserId=@userId AND CreatedAt > @since", new { userId, since = now.AddDays(-1) }, tx, cancellationToken: ct));
            if (perPhone >= _opt.OtpMaxPerPhonePerHour || perUser >= _opt.OtpMaxPerUserPerDay)
            {
                _log.LogWarning("OTP limit reached for phone {Phone} / user {UserId}", Mask(phone), userId);
                throw new BusinessRuleException("otp_rate_limited", "Too many verification codes were requested. Please try again later.");
            }
            await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.OtpChallenges SET InvalidatedAt=@now
WHERE Purpose=@purpose AND ConsumedAt IS NULL AND InvalidatedAt IS NULL AND (Phone=@phone OR (@userId IS NOT NULL AND UserId=@userId))",
                new { purpose, phone, userId, now }, tx, cancellationToken: ct));
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"INSERT INTO mkt.OtpChallenges (Purpose, Phone, UserId, CodeHash, ExpiresAt, MaxAttempts, IpAddress, CreatedAt)
OUTPUT INSERTED.Id VALUES (@purpose, @phone, @userId, @hash, @expires, @max, @ip, @now)",
                new { purpose, phone, userId, hash = OtpCodes.Hash(_keys.Otp, purpose, phone, code), expires, max = _opt.OtpMaxAttempts, ip = ip is { Length: > 64 } ? ip[..64] : ip, now },
                tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
        var r = await _messages.SendAsync(new OutboundMessage(Channels.Sms, MessagePurposes.Transactional, phone, ZaloSmsCodes.OtpTemplate, language,
            new Dictionary<string, object?> { ["code"] = code, ["minutes"] = _opt.OtpLengthMinutes }, null, null, null, $"otp:{id}"), ct);
        await using (var conn = await _db.OpenAsync(ct))
        {
            // the code must not stay readable in the message log
            await conn.ExecuteAsync(new CommandDefinition("UPDATE mkt.MessageDeliveryLogs SET Body = REPLACE(Body, @code, '******') WHERE Id=@logId",
                new { code, logId = r.DeliveryLogId }, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE mkt.OtpChallenges SET DeliveryLogId=@logId, InvalidatedAt = CASE WHEN @ok = 1 THEN NULL ELSE SYSUTCDATETIME() END WHERE Id=@id",
                new { logId = r.DeliveryLogId, ok = r.Status == DeliveryStatuses.Sent, id }, cancellationToken: ct));
        }
        if (r.Status != DeliveryStatuses.Sent)
        {
            _log.LogWarning("OTP {ChallengeId} to {Phone} not sent: {Status} {Reason} {Error}", id, Mask(phone), r.Status, r.BlockReason, r.Error);
            throw new BusinessRuleException("otp_send_failed", "The verification code could not be sent by SMS. Please try again later.");
        }
        return new OtpSendResult(id, Mask(phone), expires, _opt.OtpResendSeconds);
    }

    /// <summary>Checks the code of the latest open challenge of the user (or phone) for the purpose; returns the verified phone.</summary>
    public async Task<string> VerifyAsync(string purpose, long? userId, string? phone, string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != 6 || !code.Trim().All(char.IsDigit)) throw ValidationException.For("code", "Enter the 6-digit code");
        var normalized = phone is null ? null : RecipientNormalizer.NormalizeVnPhone(phone);
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var c = await conn.QuerySingleOrDefaultAsync<(long Id, string Phone, byte[] CodeHash, DateTime ExpiresAt, int Attempts, int MaxAttempts)?>(new CommandDefinition(@"
SELECT TOP 1 Id, Phone, CodeHash, ExpiresAt, Attempts, MaxAttempts FROM mkt.OtpChallenges WITH (UPDLOCK, ROWLOCK)
WHERE Purpose=@purpose AND ConsumedAt IS NULL AND InvalidatedAt IS NULL
  AND ((@userId IS NOT NULL AND UserId=@userId) OR (@userId IS NULL AND Phone=@normalized)) ORDER BY Id DESC",
            new { purpose, userId, normalized }, tx, cancellationToken: ct));
        if (c is null) throw new BusinessRuleException("otp_invalid", "No verification code is pending. Request a new code.");
        if (c.Value.ExpiresAt <= now) throw new BusinessRuleException("otp_expired", "The verification code expired. Request a new code.");
        if (c.Value.Attempts >= c.Value.MaxAttempts) throw new BusinessRuleException("otp_attempts_exceeded", "Too many wrong attempts. Request a new code.");
        var ok = OtpCodes.Matches(_keys.Otp, purpose, c.Value.Phone, code.Trim(), c.Value.CodeHash);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE mkt.OtpChallenges SET Attempts = Attempts + 1, ConsumedAt = CASE WHEN @ok = 1 THEN @now ELSE NULL END WHERE Id=@id",
            new { ok, now, id = c.Value.Id }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        if (!ok)
        {
            var left = c.Value.MaxAttempts - c.Value.Attempts - 1;
            throw new BusinessRuleException(left > 0 ? "otp_invalid" : "otp_attempts_exceeded",
                left > 0 ? $"The code is incorrect ({left} attempts left)." : "Too many wrong attempts. Request a new code.");
        }
        return c.Value.Phone;
    }
}
