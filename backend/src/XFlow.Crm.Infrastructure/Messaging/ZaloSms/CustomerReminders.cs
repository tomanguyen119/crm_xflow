using System.Data;
using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

/// <summary>
/// Reminders sent to customers (core.Settings key <c>messaging.customerReminders</c>). AppointmentHoursBefore: planned appointments /
/// meetings / demos / consultations are reminded this many hours before the start (each value once). PaymentDueDays: unpaid installments
/// of signed contracts are reminded this many Vietnamese calendar days before the due date (0 = on the due date). Only contacts that opted
/// in (mkt.ContactReminderPreferences) receive reminders, on their chosen channel (Zalo ZNS, SMS, or Zalo with SMS fallback).
/// </summary>
public sealed record CustomerReminderSettings
{
    public const string Key = "messaging.customerReminders";
    public bool Enabled { get; init; } = true;
    public IReadOnlyList<int> AppointmentHoursBefore { get; init; } = new[] { 24 };
    public IReadOnlyList<int> PaymentDueDays { get; init; } = new[] { 3, 0 };
    public string Language { get; init; } = "vi";

    public Dictionary<string, string[]> Validate()
    {
        var e = new Dictionary<string, string[]>();
        if (AppointmentHoursBefore is null || AppointmentHoursBefore.Count > 5 || AppointmentHoursBefore.Any(h => h is < 1 or > 168))
            e["appointmentHoursBefore"] = new[] { "Up to 5 values, each between 1 and 168 hours." };
        if (PaymentDueDays is null || PaymentDueDays.Count > 5 || PaymentDueDays.Any(d => d is < 0 or > 60))
            e["paymentDueDays"] = new[] { "Up to 5 values, each between 0 and 60 days." };
        if (Language is not ("vi" or "en")) e["language"] = new[] { "Language must be vi or en." };
        return e;
    }

    public CustomerReminderSettings Normalized() => this with
    {
        AppointmentHoursBefore = AppointmentHoursBefore.Distinct().OrderByDescending(x => x).ToArray(),
        PaymentDueDays = PaymentDueDays.Distinct().OrderByDescending(x => x).ToArray(),
    };
}

public sealed class ReminderPreferenceDto
{
    public long ContactId { get; set; }
    public bool AppointmentReminders { get; set; }
    public bool PaymentReminders { get; set; }
    public string Channel { get; set; } = ZaloSmsCodes.ReminderChannels.ZaloThenSms;
    public string? Phone { get; set; }
    public string? Source { get; set; }
    public DateTime? OptInAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? ContactPhone { get; set; }
}

public sealed class ReminderPreferenceInput
{
    public bool AppointmentReminders { get; set; }
    public bool PaymentReminders { get; set; }
    public string? Channel { get; set; }
}

public sealed record CustomerReminderRunResult(int AppointmentMessages, int PaymentMessages);

public sealed record PortalPhoneState(string? VerifiedPhone, DateTime? VerifiedAt, bool ContactLinked, string? ContactName, ReminderPreferenceDto? Preferences);

public sealed class PortalPhoneInput { public string? Phone { get; set; } public string? Code { get; set; } }

/// <summary>Reminder opt-in per contact (staff and portal), settings, and the scanner that sends the reminders.</summary>
public sealed class CustomerReminderService
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly string[] AppointmentTypes = { "APPOINTMENT", "MEETING", "DEMO", "CONSULT" };
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly IMessageService _messages;
    private readonly OtpService _otp;
    private readonly ILogger<CustomerReminderService> _log;

    public CustomerReminderService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, IMessageService messages, OtpService otp,
        ILogger<CustomerReminderService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _messages = messages; _otp = otp; _log = log; }

    // ------------------------------------------------------------------ settings
    public async Task<SettingsEnvelope<CustomerReminderSettings>> GetSettingsAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (v, at, by) = await WorkspaceSettingsStore.GetAsync(conn, null, CustomerReminderSettings.Key, new CustomerReminderSettings(), ct);
        return new(v, at, by);
    }

    public async Task<SettingsEnvelope<CustomerReminderSettings>> SaveSettingsAsync(CustomerReminderSettings input, CancellationToken ct)
    {
        var errors = input.Validate();
        if (errors.Count > 0) throw new ValidationException("The customer reminder settings are invalid.", errors);
        var value = input.Normalized();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (old, _, _) = await WorkspaceSettingsStore.GetAsync(conn, tx, CustomerReminderSettings.Key, new CustomerReminderSettings(), ct);
        await WorkspaceSettingsStore.SaveAsync(conn, tx, CustomerReminderSettings.Key, value, _user.UserId, _clock.UtcNow, ct);
        await _audit.WriteAsync(conn, tx, "settings.customer_reminders_updated", "SETTINGS", null, old, value, ct);
        await tx.CommitAsync(ct);
        return new(value, _clock.UtcNow, _user.UserId);
    }

    // ------------------------------------------------------------------ staff: per contact
    private async Task<(long Id, string? Phone)> ScopedContactAsync(IDbConnection conn, IDbTransaction? tx, long contactId, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        p.Add("id", contactId);
        var row = await conn.QuerySingleOrDefaultAsync<(long Id, string? Phone)?>(new CommandDefinition($@"SELECT ct.Id, ct.Phone FROM crm.Contacts ct
JOIN crm.Customers cu ON cu.Id = ct.CustomerId WHERE ct.Id=@id AND ct.IsDeleted=0 AND cu.IsDeleted=0 AND {scope}", p, tx, cancellationToken: ct));
        return row ?? throw new NotFoundException("Contact", contactId);
    }

    private static async Task<ReminderPreferenceDto> LoadPreferenceAsync(IDbConnection conn, IDbTransaction? tx, long contactId, string? contactPhone, CancellationToken ct)
    {
        var dto = await conn.QuerySingleOrDefaultAsync<ReminderPreferenceDto>(new CommandDefinition(@"SELECT ContactId, AppointmentReminders, PaymentReminders, Channel,
    Phone, Source, OptInAt, UpdatedAt FROM mkt.ContactReminderPreferences WHERE ContactId=@contactId", new { contactId }, tx, cancellationToken: ct))
                  ?? new ReminderPreferenceDto { ContactId = contactId };
        dto.ContactPhone = contactPhone;
        return dto;
    }

    public async Task<ReminderPreferenceDto> GetPreferenceAsync(long contactId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var c = await ScopedContactAsync(conn, null, contactId, ct);
        return await LoadPreferenceAsync(conn, null, contactId, c.Phone, ct);
    }

    /// <summary>Staff records the customer's consent (given by phone, in a meeting…); reminders go to the contact's phone.</summary>
    public async Task<ReminderPreferenceDto> SavePreferenceAsync(long contactId, ReminderPreferenceInput input, CancellationToken ct)
    {
        var channel = ValidateChannel(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var c = await ScopedContactAsync(conn, tx, contactId, ct);
        if ((input.AppointmentReminders || input.PaymentReminders) && RecipientNormalizer.NormalizeVnPhone(c.Phone ?? "") is null)
            throw new BusinessRuleException("reminder_phone_missing", "The contact has no valid Vietnamese mobile number.");
        var old = await LoadPreferenceAsync(conn, tx, contactId, c.Phone, ct);
        await UpsertAsync(conn, tx, contactId, input, channel, null, "STAFF", ct);
        await _audit.WriteAsync(conn, tx, "contact.reminder_preferences_updated", "CONTACT", contactId,
            new { old.AppointmentReminders, old.PaymentReminders, old.Channel }, new { input.AppointmentReminders, input.PaymentReminders, channel, source = "STAFF" }, ct);
        await tx.CommitAsync(ct);
        return await LoadPreferenceAsync(conn, null, contactId, c.Phone, ct);
    }

    private static string ValidateChannel(ReminderPreferenceInput input)
    {
        var channel = (input.Channel ?? ZaloSmsCodes.ReminderChannels.ZaloThenSms).Trim().ToUpperInvariant();
        if (!ZaloSmsCodes.ReminderChannels.All.Contains(channel)) throw ValidationException.For("channel", "Channel must be ZALO, SMS or ZALO_THEN_SMS");
        return channel;
    }

    private async Task UpsertAsync(IDbConnection conn, IDbTransaction tx, long contactId, ReminderPreferenceInput input, string channel, string? phone, string source,
        CancellationToken ct)
    {
        var any = input.AppointmentReminders || input.PaymentReminders;
        await conn.ExecuteAsync(new CommandDefinition(@"
MERGE mkt.ContactReminderPreferences WITH (HOLDLOCK) AS t USING (SELECT @contactId AS ContactId) AS s ON t.ContactId = s.ContactId
WHEN MATCHED THEN UPDATE SET AppointmentReminders=@appt, PaymentReminders=@pay, Channel=@channel, Phone=@phone, Source=@source,
    OptInAt = CASE WHEN @any = 1 THEN COALESCE(t.OptInAt, @now) ELSE NULL END, UpdatedAt=@now, UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT (ContactId, AppointmentReminders, PaymentReminders, Channel, Phone, Source, OptInAt, UpdatedAt, UpdatedBy)
    VALUES (@contactId, @appt, @pay, @channel, @phone, @source, CASE WHEN @any = 1 THEN @now END, @now, @uid);",
            new { contactId, appt = input.AppointmentReminders, pay = input.PaymentReminders, channel, phone, source, any, now = _clock.UtcNow, uid = _user.UserId },
            tx, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ portal: own phone + own contact
    private async Task<(long UserId, long CustomerId, long? ContactId, string? ContactName, string? ContactPhone)> PortalUserAsync(IDbConnection conn, IDbTransaction? tx,
        CancellationToken ct)
    {
        if (_user.UserId is not { } uid || _user.CustomerId is not { } cid) throw new ForbiddenException();
        var contact = await conn.QueryFirstOrDefaultAsync<(long Id, string FullName, string? Phone)?>(new CommandDefinition(@"
SELECT TOP 1 ct.Id, ct.FullName, ct.Phone FROM crm.Contacts ct JOIN sec.Users u ON u.Id=@uid
WHERE ct.CustomerId=@cid AND ct.IsDeleted=0 AND ct.NormalizedEmail = LOWER(u.Email) ORDER BY ct.IsPrimary DESC, ct.Id",
            new { uid, cid }, tx, cancellationToken: ct));
        return (uid, cid, contact?.Id, contact?.FullName, contact?.Phone);
    }

    public async Task<PortalPhoneState> GetPortalStateAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var u = await PortalUserAsync(conn, null, ct);
        var v = await conn.QuerySingleOrDefaultAsync<(string Phone, DateTime VerifiedAt)?>(new CommandDefinition(
            "SELECT Phone, VerifiedAt FROM mkt.PhoneVerifications WHERE UserId=@uid", new { uid = u.UserId }, cancellationToken: ct));
        var prefs = u.ContactId is { } id ? await LoadPreferenceAsync(conn, null, id, u.ContactPhone, ct) : null;
        if (prefs is not null) prefs.ContactPhone = null; // the CRM record's phone is internal data
        return new PortalPhoneState(v is null ? null : "0" + v.Value.Phone[2..], v?.VerifiedAt, u.ContactId is not null, u.ContactName, prefs);
    }

    public async Task<OtpSendResult> RequestPortalOtpAsync(PortalPhoneInput input, string language, CancellationToken ct)
    {
        if (_user.UserId is not { } uid || _user.CustomerId is null) throw new ForbiddenException();
        return await _otp.SendAsync(ZaloSmsCodes.OtpPurposes.PortalPhone, input.Phone ?? "", uid, _user.IpAddress, language, ct);
    }

    public async Task<PortalPhoneState> VerifyPortalOtpAsync(PortalPhoneInput input, CancellationToken ct)
    {
        if (_user.UserId is not { } uid || _user.CustomerId is null) throw new ForbiddenException();
        var phone = await _otp.VerifyAsync(ZaloSmsCodes.OtpPurposes.PortalPhone, uid, null, input.Code, ct);
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
MERGE mkt.PhoneVerifications WITH (HOLDLOCK) AS t USING (SELECT @uid AS UserId) AS s ON t.UserId = s.UserId
WHEN MATCHED THEN UPDATE SET Phone=@phone, VerifiedAt=@now
WHEN NOT MATCHED THEN INSERT (UserId, Phone, VerifiedAt) VALUES (@uid, @phone, @now);
UPDATE mkt.ContactReminderPreferences SET Phone=@phone, UpdatedAt=@now
WHERE Source='PORTAL' AND UpdatedBy=@uid;", new { uid, phone, now = _clock.UtcNow }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "portal.phone_verified", "USER", uid, null, new { phone = OtpService.Mask(phone) }, ct);
            await tx.CommitAsync(ct);
        }
        return await GetPortalStateAsync(ct);
    }

    /// <summary>The customer opts in / out of reminders for their own contact record; opting in needs a verified phone.</summary>
    public async Task<PortalPhoneState> SavePortalPreferenceAsync(ReminderPreferenceInput input, CancellationToken ct)
    {
        var channel = ValidateChannel(input);
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var u = await PortalUserAsync(conn, tx, ct);
            if (u.ContactId is not { } contactId)
                throw new BusinessRuleException("portal_contact_not_linked", "Your account is not linked to a contact of your company. Please ask your account manager.");
            var phone = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Phone FROM mkt.PhoneVerifications WHERE UserId=@uid",
                new { uid = u.UserId }, tx, cancellationToken: ct));
            if ((input.AppointmentReminders || input.PaymentReminders) && phone is null)
                throw new BusinessRuleException("phone_not_verified", "Verify your phone number before turning reminders on.");
            var old = await LoadPreferenceAsync(conn, tx, contactId, null, ct);
            await UpsertAsync(conn, tx, contactId, input, channel, phone, "PORTAL", ct);
            await _audit.WriteAsync(conn, tx, "contact.reminder_preferences_updated", "CONTACT", contactId,
                new { old.AppointmentReminders, old.PaymentReminders, old.Channel }, new { input.AppointmentReminders, input.PaymentReminders, channel, source = "PORTAL" }, ct);
            await tx.CommitAsync(ct);
        }
        return await GetPortalStateAsync(ct);
    }

    // ------------------------------------------------------------------ scanner
    private sealed class Recipient
    {
        public long ContactId { get; set; }
        public string FullName { get; set; } = "";
        public string? Phone { get; set; }
        public string? ContactPhone { get; set; }
        public string Channel { get; set; } = "";
        public string? PreferredPhone => RecipientNormalizer.NormalizeVnPhone(Phone ?? ContactPhone ?? "");
    }

    private sealed class AppointmentRow
    {
        public long Id { get; set; }
        public string EntityType { get; set; } = "";
        public long EntityId { get; set; }
        public long? CustomerId { get; set; }
        public string Subject { get; set; } = "";
        public DateTime ActivityAt { get; set; }
        public string? Location { get; set; }
        public string? OwnerName { get; set; }
    }

    /// <summary>Sends the due reminders (idempotent: every message carries a de-duplication key). Called by the workspace reminder worker.</summary>
    public async Task<CustomerReminderRunResult> RunAsync(DateTime now, CancellationToken ct = default)
    {
        CustomerReminderSettings s;
        await using (var conn = await _db.OpenAsync(ct))
            (s, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, CustomerReminderSettings.Key, new CustomerReminderSettings(), ct);
        if (!s.Enabled) return new CustomerReminderRunResult(0, 0);
        s = s.Normalized();
        var r = new CustomerReminderRunResult(await AppointmentsAsync(now, s, ct), await PaymentsAsync(now, s, ct));
        if (r.AppointmentMessages + r.PaymentMessages > 0) _log.LogInformation("Customer reminders sent: {@Result}", r);
        return r;
    }

    private const string RecipientSelect = @"SELECT ct.Id AS ContactId, ct.FullName, p.Phone, ct.Phone AS ContactPhone, p.Channel
FROM mkt.ContactReminderPreferences p JOIN crm.Contacts ct ON ct.Id = p.ContactId AND ct.IsDeleted = 0";

    private async Task<int> AppointmentsAsync(DateTime now, CustomerReminderSettings s, CancellationToken ct)
    {
        if (s.AppointmentHoursBefore.Count == 0) return 0;
        var maxHours = s.AppointmentHoursBefore.Max();
        List<AppointmentRow> rows;
        await using (var conn = await _db.OpenAsync(ct))
            rows = (await conn.QueryAsync<AppointmentRow>(new CommandDefinition(@"
SELECT a.Id, a.EntityType, a.EntityId, a.CustomerId, a.Subject, a.ActivityAt, a.Location, u.FullName AS OwnerName
FROM crm.Activities a LEFT JOIN sec.Users u ON u.Id = a.UserId
WHERE a.IsDeleted = 0 AND a.Status = 'PLANNED' AND a.ActivityType IN @types AND a.ActivityAt > @now AND a.ActivityAt <= @horizon",
                new { types = AppointmentTypes, now, horizon = now.AddHours(maxHours) }, cancellationToken: ct))).ToList();
        var n = 0;
        foreach (var a in rows)
        {
            var hoursUntil = (int)Math.Ceiling((a.ActivityAt - now).TotalHours);
            var window = s.AppointmentHoursBefore.Where(h => h >= hoursUntil).OrderBy(h => h).Cast<int?>().FirstOrDefault();
            if (window is null) continue;
            List<Recipient> recipients;
            await using (var conn = await _db.OpenAsync(ct))
                recipients = (await conn.QueryAsync<Recipient>(new CommandDefinition($@"{RecipientSelect}
WHERE p.AppointmentReminders = 1 AND (
    (@EntityType = 'CONTACT' AND ct.Id = @EntityId)
 OR (@EntityType = 'LEAD' AND ct.Id = (SELECT ContactId FROM crm.Leads WHERE Id = @EntityId))
 OR (@EntityType NOT IN ('CONTACT','LEAD') AND ct.CustomerId = @CustomerId))", new { a.EntityType, a.EntityId, a.CustomerId }, cancellationToken: ct))).ToList();
            var local = VietnamTime.ToLocal(a.ActivityAt);
            foreach (var rc in recipients)
            {
                var ctx = new Dictionary<string, object?>
                {
                    ["contactName"] = rc.FullName, ["subject"] = a.Subject, ["startAt"] = local.ToString("HH:mm dd/MM/yyyy", Vi),
                    ["startTime"] = local.ToString("HH:mm", Vi), ["startDate"] = local.ToString("dd/MM/yyyy", Vi), ["location"] = a.Location,
                    ["locationText"] = string.IsNullOrWhiteSpace(a.Location) ? "" : $" - {a.Location}", ["ownerName"] = a.OwnerName ?? "xFlow",
                };
                if (await SendAsync(rc, ZaloSmsCodes.AppointmentTemplate, s.Language, ctx, $"rem:appt:{a.Id}:{a.ActivityAt:yyyyMMddHHmm}:{window}:{rc.ContactId}", ct)) n++;
            }
        }
        return n;
    }

    private async Task<int> PaymentsAsync(DateTime now, CustomerReminderSettings s, CancellationToken ct)
    {
        if (s.PaymentDueDays.Count == 0) return 0;
        var today = VietnamTime.Today(now);
        List<(long PaymentScheduleId, long ContractId, string ContractCode, long CustomerId, string CustomerName, string? InstallmentName, DateTime DueDate, decimal RemainingAmount)> rows;
        await using (var conn = await _db.OpenAsync(ct))
            rows = (await conn.QueryAsync<(long, long, string, long, string, string?, DateTime, decimal)>(new CommandDefinition(@"
SELECT PaymentScheduleId, ContractId, ContractCode, CustomerId, CustomerName, InstallmentName, DueDate, RemainingAmount FROM sales.vReceivables
WHERE Status IN ('PENDING','PARTIAL') AND RemainingAmount > 0 AND ContractStatus IN @payable AND DueDate >= @today AND DueDate <= @until",
                new { today, until = today.AddDays(s.PaymentDueDays.Max()), payable = ContractStatuses.Payable }, cancellationToken: ct))).ToList();
        var n = 0;
        foreach (var r in rows)
        {
            var daysUntil = (r.DueDate.Date - today).Days;
            if (WorkspaceReminderScanner.DueWindow(s.PaymentDueDays, daysUntil) is not { } window) continue;
            List<Recipient> recipients;
            await using (var conn = await _db.OpenAsync(ct))
                recipients = (await conn.QueryAsync<Recipient>(new CommandDefinition($"{RecipientSelect} WHERE p.PaymentReminders = 1 AND ct.CustomerId = @CustomerId",
                    new { r.CustomerId }, cancellationToken: ct))).ToList();
            foreach (var rc in recipients)
            {
                var ctx = new Dictionary<string, object?>
                {
                    ["contactName"] = rc.FullName, ["customerName"] = r.CustomerName, ["contractCode"] = r.ContractCode,
                    ["installmentName"] = r.InstallmentName ?? "", ["amount"] = r.RemainingAmount.ToString("N0", Vi), ["dueDate"] = r.DueDate.ToString("dd/MM/yyyy", Vi),
                    ["daysUntil"] = daysUntil,
                };
                if (await SendAsync(rc, ZaloSmsCodes.PaymentTemplate, s.Language, ctx, $"rem:pay:{r.PaymentScheduleId}:{r.DueDate:yyyyMMdd}:{window}:{rc.ContactId}", ct)) n++;
            }
        }
        return n;
    }

    /// <summary>A reminder already sent, or (Zalo with SMS fallback) already attempted on SMS.</summary>
    private async Task<bool> AlreadyDoneAsync(string dedupe, string channel, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT COUNT(*) FROM mkt.MessageDeliveryLogs
WHERE DedupeKey = @sms OR (DedupeKey = @zalo AND (@channel <> 'ZALO_THEN_SMS' OR Status IN ('SENT','DELIVERED')))",
            new { sms = dedupe + ":SMS", zalo = dedupe + ":ZALO", channel }, cancellationToken: ct)) > 0;
    }

    /// <summary>Zalo first when chosen (falls back to SMS for ZALO_THEN_SMS when Zalo is blocked / fails / has no template). True when a message was sent.</summary>
    private async Task<bool> SendAsync(Recipient rc, string template, string language, Dictionary<string, object?> ctx, string dedupe, CancellationToken ct)
    {
        if (rc.PreferredPhone is not { } phone) return false;
        if (await AlreadyDoneAsync(dedupe, rc.Channel, ct)) return false;
        SendResult? zalo = null;
        if (rc.Channel is ZaloSmsCodes.ReminderChannels.Zalo or ZaloSmsCodes.ReminderChannels.ZaloThenSms)
        {
            zalo = await _messages.SendAsync(new OutboundMessage(Channels.Zalo, MessagePurposes.Transactional, phone, template, language, ctx, "CONTACT", rc.ContactId,
                null, dedupe + ":ZALO"), ct);
            if (zalo.Status == DeliveryStatuses.Sent || rc.Channel == ZaloSmsCodes.ReminderChannels.Zalo) return zalo.Status == DeliveryStatuses.Sent;
        }
        var sms = await _messages.SendAsync(new OutboundMessage(Channels.Sms, MessagePurposes.Transactional, phone, template, language, ctx, "CONTACT", rc.ContactId,
            null, dedupe + ":SMS"), ct);
        if (sms.Status != DeliveryStatuses.Sent)
            _log.LogWarning("Customer reminder {Dedupe} to contact {ContactId} not sent: zalo {Zalo}, sms {Sms} {Reason}", dedupe, rc.ContactId, zalo?.Status, sms.Status, sms.BlockReason ?? sms.Error);
        return sms.Status == DeliveryStatuses.Sent;
    }
}
