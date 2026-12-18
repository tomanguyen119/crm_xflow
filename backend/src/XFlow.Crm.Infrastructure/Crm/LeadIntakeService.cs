using System.Data;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

/// <summary>Normalised view of an intake command (all values cleaned and validated).</summary>
internal sealed record NormalizedLead(
    string? FullName, string? Phone, string? NormalizedPhone, string? Email, string? NormalizedEmail, string? JobTitle,
    string? CompanyName, string? NormalizedCompanyName, string? TaxCode, string? Industry, string? CompanySize, int? EmployeeCount,
    string? Address, string? Province, string? Website, string? WebsiteDomain, string? EmailDomain, string RequestType, string SourceChannel,
    string? SourceWebsite);

/// <summary>
/// The single entry point for every new lead (website forms via the integration hub, discovery, manual entry, import).
/// One transaction: normalise → duplicate detection → customer/contact linking → product resolution → scoring →
/// assignment → follow-up task → owner notification → audit → lead.created event (outbox).
/// </summary>
public sealed class LeadIntakeService : ILeadIntakeService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ITaskWriter _tasks;
    private readonly ILeadAssignmentService _assignment;
    private readonly IServiceProvider _services;
    private readonly IClock _clock;
    private readonly ILogger<LeadIntakeService> _log;

    public LeadIntakeService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, ITaskWriter tasks,
        ILeadAssignmentService assignment, IServiceProvider services, IClock clock, ILogger<LeadIntakeService> log)
    {
        _db = db; _user = user; _audit = audit; _events = events; _tasks = tasks; _assignment = assignment; _services = services; _clock = clock; _log = log;
    }

    public async Task<LeadIntakeResult> IntakeAsync(LeadIntakeCommand cmd, CancellationToken ct = default)
    {
        var n = Normalize(cmd);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var result = await IntakeCoreAsync(conn, tx, cmd, n, ct);
            await tx.CommitAsync(ct);
            _log.LogInformation("Lead {LeadCode} ({LeadId}) received via {Channel}/{Website}: duplicate={IsDuplicate} score={Score} owner={Owner}",
                result.LeadCode, result.LeadId, n.SourceChannel, n.SourceWebsite, result.IsDuplicate, result.Score, result.OwnerUserId);
            return result;
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    internal static NormalizedLead Normalize(LeadIntakeCommand cmd)
    {
        var errors = new Dictionary<string, string[]>();
        var requestType = CrmSql.Upper(cmd.RequestType) ?? RequestTypes.Manual;
        var channel = CrmSql.Upper(cmd.SourceChannel) ?? "MANUAL";
        if (!CrmCodes.In(requestType, CrmCodes.RequestTypes)) errors["requestType"] = new[] { $"Invalid request type '{cmd.RequestType}'." };
        if (!CrmCodes.In(channel, CrmCodes.SourceChannels)) errors["sourceChannel"] = new[] { $"Invalid source channel '{cmd.SourceChannel}'." };

        var phone = CrmSql.Trim(cmd.Phone, 30);
        var email = CrmSql.Trim(cmd.Email, 256);
        var normPhone = ContactNormalizer.NormalizePhone(phone);
        var normEmail = ContactNormalizer.NormalizeEmail(email);
        if (email is not null && normEmail is null) errors["email"] = new[] { $"Invalid email '{email}'." };
        var company = CrmSql.Trim(cmd.CompanyName, 300);
        var taxRaw = CrmSql.Trim(cmd.TaxCode, 20);
        var tax = ContactNormalizer.NormalizeTaxCode(taxRaw);
        if (taxRaw is not null && tax is null) errors["taxCode"] = new[] { $"Invalid tax code '{taxRaw}'." };
        if (normPhone is null && normEmail is null && company is null)
            errors["contact"] = new[] { "A valid phone number, an email or a company name is required." };
        var size = CrmSql.Trim(cmd.CompanySize, 20);
        if (size is not null && !CrmCodes.CompanySizes.Contains(size)) errors["companySize"] = new[] { $"Invalid company size '{size}'." };
        if (cmd.EmployeeCount is < 0) errors["employeeCount"] = new[] { "Employee count cannot be negative." };
        if (cmd.Budget is < 0) errors["budget"] = new[] { "Budget cannot be negative." };
        if (errors.Count > 0) throw new ValidationException("The lead data is invalid.", errors);

        var website = CrmSql.Trim(cmd.Website, 300);
        var emailDomain = normEmail?.Split('@')[1];
        var sourceWebsite = CrmSql.Trim(cmd.SourceWebsite, 300);
        sourceWebsite = sourceWebsite is null ? null : CrmSql.Trim(ContactNormalizer.ExtractDomain(sourceWebsite) ?? sourceWebsite.ToLowerInvariant(), 100);
        var fullName = CrmSql.Trim(cmd.FullName, 200) ?? (company is not null ? CrmSql.Trim(company, 200) : null) ?? normEmail ?? normPhone;
        return new NormalizedLead(fullName, phone, normPhone, email is null ? null : normEmail, normEmail, CrmSql.Trim(cmd.JobTitle, 150),
            company, ContactNormalizer.NormalizeCompanyName(company), tax, CrmSql.Trim(cmd.Industry, 150), size, cmd.EmployeeCount,
            CrmSql.Trim(cmd.Address, 500), CrmSql.Trim(cmd.Province, 100), website, ContactNormalizer.ExtractDomain(website), emailDomain,
            requestType, channel, sourceWebsite);
    }

    private sealed record ExistingLead(long Id, string Code, long? OwnerUserId, string Status, long? DuplicateOfLeadId, long? CustomerId, DateTime CreatedAt);

    private async Task<LeadIntakeResult> IntakeCoreAsync(IDbConnection conn, IDbTransaction tx, LeadIntakeCommand cmd, NormalizedLead n, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // Serialise intake so that two registrations of the same person arriving together are detected as duplicates.
        await CrmSql.AcquireAppLockAsync(conn, tx, "crm:lead-intake", ct: ct);

        // ---- duplicate detection -----------------------------------------------------------------
        ExistingLead? original = null;
        var priorRegistrations = 0;
        if (n.NormalizedPhone is not null || n.NormalizedEmail is not null || n.TaxCode is not null)
        {
            var matches = (await conn.QueryAsync<ExistingLead>(new CommandDefinition(@"
SELECT Id, Code, OwnerUserId, Status, DuplicateOfLeadId, CustomerId, CreatedAt
FROM crm.Leads
WHERE IsDeleted = 0
  AND ((@phone IS NOT NULL AND NormalizedPhone = @phone) OR (@email IS NOT NULL AND NormalizedEmail = @email) OR (@tax IS NOT NULL AND TaxCode = @tax))",
                new { phone = n.NormalizedPhone, email = n.NormalizedEmail, tax = n.TaxCode }, tx, cancellationToken: ct))).ToList();

            priorRegistrations = matches.Count;
            var windowStart = now.AddDays(-CrmCodes.DuplicateWindowDays);
            var recent = matches.Where(m => m.CreatedAt >= windowStart)
                .OrderBy(m => m.Status == LeadStatuses.Duplicate ? 1 : 0).ThenBy(m => m.CreatedAt).FirstOrDefault();
            if (recent is not null)
            {
                var originalId = recent.Status == LeadStatuses.Duplicate && recent.DuplicateOfLeadId is not null ? recent.DuplicateOfLeadId.Value : recent.Id;
                original = originalId == recent.Id ? recent : matches.FirstOrDefault(m => m.Id == originalId)
                    ?? await conn.QuerySingleAsync<ExistingLead>(new CommandDefinition(
                        "SELECT Id, Code, OwnerUserId, Status, DuplicateOfLeadId, CustomerId, CreatedAt FROM crm.Leads WHERE Id=@originalId",
                        new { originalId }, tx, cancellationToken: ct));
            }
        }
        var isDuplicate = original is not null;

        // ---- customer / contact linking --------------------------------------------------------------
        var (customerId, contactId) = await CustomerMatcher.FindAsync(conn, tx, n.TaxCode, n.NormalizedPhone, n.NormalizedEmail, n.EmailDomain, n.WebsiteDomain, ct);
        customerId ??= original?.CustomerId;

        // ---- product resolution ------------------------------------------------------------------------
        var (productLine, productId) = await ResolveProductAsync(conn, tx, cmd, ct);

        // ---- scoring ---------------------------------------------------------------------------------
        var scoring = _services.GetService<ILeadScoringConfigProvider>() is { } scoringProvider ? await scoringProvider.GetAsync(ct) : null;
        var score = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = productLine, Industry = n.Industry, CompanySize = n.CompanySize, EmployeeCount = n.EmployeeCount,
            RequestType = n.RequestType, CompanyName = n.CompanyName, TaxCode = n.TaxCode, Email = n.NormalizedEmail, Phone = n.NormalizedPhone ?? n.Phone,
            Website = n.Website, Needs = cmd.Needs, Message = cmd.Message, Budget = cmd.Budget, JobTitle = n.JobTitle,
            InteractionCount = priorRegistrations, MarketingConsent = cmd.MarketingConsent
        }, scoring);

        // ---- assignment ------------------------------------------------------------------------------
        var assignment = isDuplicate
            ? new AssignmentDecision(original!.OwnerUserId, null, "DUPLICATE", $"Kept the owner of the original lead {original.Code}.")
            : await _assignment.ChooseAsync(conn, tx, new AssignmentRequest(productLine, n.Province, n.SourceChannel, n.SourceWebsite, cmd.OwnerUserId, cmd.DefaultOwnerUserId), ct);
        long? ownerId = assignment.OwnerUserId;

        // ---- insert ------------------------------------------------------------------------------------
        var inserted = await conn.QuerySingleAsync<(long Id, string Code)>(new CommandDefinition(@"
INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone, Email, NormalizedEmail, JobTitle, CompanyName, NormalizedCompanyName, TaxCode,
  Industry, CompanySize, EmployeeCount, Address, Province, Website, ProductLine, ProductId, Needs, Message, Budget, RequestType, SourceChannel,
  SourceApplicationId, SourceWebsite, LandingPage, Referrer, UtmSource, UtmMedium, UtmCampaign, UtmContent, UtmTerm, MarketingConsent, ConsentAt,
  Status, Score, Grade, Qualification, ScoreReasonsJson, ScoredAt, Priority, OwnerUserId, AssignedAt, CustomerId, ContactId, DuplicateOfLeadId,
  RegisteredAt, ExternalRef, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id, INSERTED.Code
VALUES (@FullName, @Phone, @NormalizedPhone, @Email, @NormalizedEmail, @JobTitle, @CompanyName, @NormalizedCompanyName, @TaxCode,
  @Industry, @CompanySize, @EmployeeCount, @Address, @Province, @Website, @ProductLine, @ProductId, @Needs, @Message, @Budget, @RequestType, @SourceChannel,
  @SourceApplicationId, @SourceWebsite, @LandingPage, @Referrer, @UtmSource, @UtmMedium, @UtmCampaign, @UtmContent, @UtmTerm, @MarketingConsent, @ConsentAt,
  @Status, @Score, @Grade, @Qualification, @ScoreReasonsJson, @now, @Priority, @OwnerUserId, @AssignedAt, @CustomerId, @ContactId, @DuplicateOfLeadId,
  @RegisteredAt, @ExternalRef, @now, @CreatedBy)",
            new
            {
                n.FullName, n.Phone, n.NormalizedPhone, Email = n.NormalizedEmail ?? n.Email, n.NormalizedEmail, n.JobTitle, n.CompanyName, n.NormalizedCompanyName, n.TaxCode,
                n.Industry, n.CompanySize, n.EmployeeCount, n.Address, n.Province, n.Website, ProductLine = productLine, ProductId = productId,
                Needs = CrmSql.Trim(cmd.Needs, 2000), Message = CrmSql.Trim(cmd.Message, 4000), cmd.Budget, n.RequestType, n.SourceChannel,
                cmd.SourceApplicationId, n.SourceWebsite, LandingPage = CrmSql.Trim(cmd.LandingPage, 1000), Referrer = CrmSql.Trim(cmd.Referrer, 1000),
                UtmSource = CrmSql.Trim(cmd.UtmSource, 200), UtmMedium = CrmSql.Trim(cmd.UtmMedium, 200), UtmCampaign = CrmSql.Trim(cmd.UtmCampaign, 200),
                UtmContent = CrmSql.Trim(cmd.UtmContent, 200), UtmTerm = CrmSql.Trim(cmd.UtmTerm, 200), cmd.MarketingConsent,
                ConsentAt = cmd.MarketingConsent ? (DateTime?)(cmd.RegisteredAt ?? now) : null,
                Status = isDuplicate ? LeadStatuses.Duplicate : LeadStatuses.New, score.Score, score.Grade, score.Qualification,
                ScoreReasonsJson = JsonDefaults.Serialize(score.Reasons), now, score.Priority, OwnerUserId = ownerId,
                AssignedAt = ownerId is null ? (DateTime?)null : now, CustomerId = customerId, ContactId = contactId,
                DuplicateOfLeadId = original?.Id, RegisteredAt = cmd.RegisteredAt ?? now, ExternalRef = CrmSql.Trim(cmd.ExternalRef, 200), CreatedBy = _user.UserId
            }, tx, cancellationToken: ct));

        long? taskId = null;
        var websiteLabel = n.SourceWebsite ?? n.SourceChannel.ToLowerInvariant();
        if (isDuplicate)
        {
            // Record the re-registration on the original lead instead of creating another follow-up task.
            await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt, UserId, CreatedBy)
VALUES ('LEAD', @originalId, @customerId, 'SYSTEM', @subject, @content, @now, NULL, @me);
UPDATE crm.Leads SET LastActivityAt = @now WHERE Id = @originalId;",
                new
                {
                    originalId = original!.Id, customerId = original.CustomerId ?? customerId, now, me = _user.UserId,
                    subject = CrmSql.Trim($"Khách đăng ký lại từ {websiteLabel}", 300),
                    content = $"Lead trùng {inserted.Code} ({RequestTypes.Label(n.RequestType)}). {CrmSql.Trim(cmd.Needs ?? cmd.Message, 1000)}".Trim()
                }, tx, cancellationToken: ct));
        }
        else
        {
            var dueHours = score.Priority == "HIGH" ? 4 : 24;
            taskId = await _tasks.CreateAsync(conn, tx, new CreateTaskCommand(
                $"Liên hệ lead {inserted.Code} - {n.FullName}",
                $"Lead {RequestTypes.Label(n.RequestType)} {ProductLines.DisplayName(productLine)} từ {websiteLabel}. Điểm {score.Score} ({score.Grade}).",
                "CALL", "LEAD", inserted.Id, ownerId, now.AddHours(dueHours), score.Priority, $"lead-intake:{inserted.Id}"), ct);
        }

        // ---- notification (INotificationWriter is provided by the Identity/System module when registered) ----------
        if (ownerId is not null && _services.GetService<INotificationWriter>() is { } notifier)
        {
            var title = isDuplicate
                ? $"Khách đăng ký lại: {n.FullName} ({original!.Code})"
                : $"Lead mới {inserted.Code}: {n.FullName} ({ProductLines.DisplayName(productLine)})";
            await notifier.NotifyAsync(conn, tx, ownerId.Value, isDuplicate ? "LEAD_DUPLICATE" : "LEAD_ASSIGNED", title,
                $"Nguồn: {websiteLabel}. Điểm {score.Score} ({score.Grade}), ưu tiên {score.Priority}.",
                $"/leads/{(isDuplicate ? original!.Id : inserted.Id)}", "LEAD", isDuplicate ? original!.Id : inserted.Id, ct);
        }

        await LeadEnrichmentLog.RecordIntakeAsync(conn, tx, inserted.Id, cmd, n, original?.Id, customerId, contactId, assignment, _user.UserId, ct);

        await _audit.WriteAsync(conn, tx, "lead.created", "LEAD", inserted.Id, null, new
        {
            inserted.Code, n.FullName, n.NormalizedPhone, n.NormalizedEmail, n.CompanyName, n.TaxCode, productLine, n.RequestType, n.SourceChannel,
            n.SourceWebsite, cmd.SourceApplicationId, score.Score, score.Grade, score.Qualification, score.Priority, OwnerUserId = ownerId, CustomerId = customerId,
            IsDuplicate = isDuplicate, DuplicateOfLeadId = original?.Id
        }, ct);

        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.LeadCreated, "LEAD", inserted.Id, new
        {
            id = inserted.Id, code = inserted.Code, fullName = n.FullName, email = n.NormalizedEmail ?? n.Email, phone = n.NormalizedPhone ?? n.Phone,
            productLine, requestType = n.RequestType, sourceChannel = n.SourceChannel, sourceWebsite = n.SourceWebsite, ownerUserId = ownerId,
            score = score.Score, grade = score.Grade, qualification = score.Qualification, priority = score.Priority, isDuplicate, duplicateOfLeadId = original?.Id,
            customerId, sourceApplicationId = cmd.SourceApplicationId, marketingConsent = cmd.MarketingConsent
        }, OriginApplicationId: cmd.SourceApplicationId), ct);

        return new LeadIntakeResult(inserted.Id, inserted.Code, isDuplicate, original?.Id, customerId, score.Score, score.Grade, ownerId, taskId);
    }

    private sealed class ProductRef { public long Id { get; set; } public string ProductLine { get; set; } = ""; }
    private sealed class AppRef { public long Id { get; set; } public string? Website { get; set; } public string? ProductLine { get; set; } }

    /// <summary>Product line from the command, else from the product code, else from the source integration application.</summary>
    private static async Task<(string? Line, long? ProductId)> ResolveProductAsync(IDbConnection conn, IDbTransaction tx, LeadIntakeCommand cmd, CancellationToken ct)
    {
        var line = CrmSql.Upper(cmd.ProductLine);
        if (line is not null && !ProductLines.All.Contains(line))
            throw ValidationException.For("productLine", $"Unknown product line '{cmd.ProductLine}'.");
        long? productId = null;
        if (CrmSql.Upper(cmd.ProductCode) is { } code)
        {
            var p = await conn.QuerySingleOrDefaultAsync<ProductRef>(new CommandDefinition(
                "SELECT Id, ProductLine FROM crm.Products WHERE Code=@code AND IsDeleted=0", new { code }, tx, cancellationToken: ct));
            if (p is null) throw ValidationException.For("productCode", $"Unknown product code '{cmd.ProductCode}'.");
            productId = p.Id;
            line ??= p.ProductLine;
        }
        if (line is null && (cmd.SourceApplicationId is not null || cmd.SourceWebsite is not null))
        {
            var domain = ContactNormalizer.ExtractDomain(cmd.SourceWebsite);
            var apps = (await conn.QueryAsync<AppRef>(new CommandDefinition(
                "SELECT Id, Website, ProductLine FROM intg.IntegrationApplications", transaction: tx, cancellationToken: ct))).ToList();
            var app = apps.FirstOrDefault(a => cmd.SourceApplicationId is not null && a.Id == cmd.SourceApplicationId)
                      ?? (domain is null ? null : apps.FirstOrDefault(a => ContactNormalizer.ExtractDomain(a.Website) == domain));
            if (app?.ProductLine is not null && ProductLines.All.Contains(app.ProductLine)) line = app.ProductLine;
        }
        if (line is not null && productId is null)
        {
            productId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
SELECT TOP 1 Id FROM crm.Products WHERE ProductLine=@line AND IsDeleted=0 AND IsActive=1
ORDER BY CASE WHEN Code=@line THEN 0 WHEN Category='SOFTWARE' THEN 1 ELSE 2 END, Id", new { line }, tx, cancellationToken: ct));
        }
        return (line, productId);
    }
}

/// <summary>Finds an existing customer (and contact) for the given company / person facts.</summary>
internal static class CustomerMatcher
{
    private sealed class ContactRef { public long Id { get; set; } public long? CustomerId { get; set; } }

    /// <summary>
    /// Customer lookup order: tax code → existing contact phone/email → corporate email domain / website domain = Customers.WebsiteDomain.
    /// Returns the matched contact id when the contact belongs to the matched customer (or has no customer).
    /// </summary>
    public static async Task<(long? CustomerId, long? ContactId)> FindAsync(IDbConnection conn, IDbTransaction? tx, string? taxCode,
        string? normPhone, string? normEmail, string? emailDomain, string? websiteDomain, CancellationToken ct)
    {
        ContactRef? contact = null;
        if (normPhone is not null || normEmail is not null)
        {
            contact = await conn.QueryFirstOrDefaultAsync<ContactRef>(new CommandDefinition(@"
SELECT TOP 1 ct.Id, cu.Id AS CustomerId FROM crm.Contacts ct
LEFT JOIN crm.Customers cu ON cu.Id = ct.CustomerId AND cu.IsDeleted = 0
WHERE ct.IsDeleted = 0 AND ((@normEmail IS NOT NULL AND ct.NormalizedEmail = @normEmail) OR (@normPhone IS NOT NULL AND ct.NormalizedPhone = @normPhone))
ORDER BY CASE WHEN ct.NormalizedEmail = @normEmail THEN 0 ELSE 1 END, CASE WHEN cu.Id IS NULL THEN 1 ELSE 0 END, ct.IsPrimary DESC, ct.Id",
                new { normEmail, normPhone }, tx, cancellationToken: ct));
        }

        long? customerId = null;
        if (taxCode is not null)
            customerId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT TOP 1 Id FROM crm.Customers WHERE IsDeleted=0 AND TaxCode=@taxCode", new { taxCode }, tx, cancellationToken: ct));
        customerId ??= contact?.CustomerId;
        if (customerId is null)
        {
            foreach (var domain in new[] { emailDomain, websiteDomain })
            {
                if (domain is null || CrmCodes.IsSharedDomain(domain)) continue;
                customerId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT TOP 1 Id FROM crm.Customers WHERE IsDeleted=0 AND WebsiteDomain=@domain ORDER BY Id", new { domain }, tx, cancellationToken: ct));
                if (customerId is not null) break;
            }
        }
        var contactId = contact is not null && (contact.CustomerId is null || contact.CustomerId == customerId) ? contact.Id : (long?)null;
        return (customerId, contactId);
    }
}
