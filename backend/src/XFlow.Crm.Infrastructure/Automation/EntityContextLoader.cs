using System.Data;
using System.Text.Json;
using Dapper;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>
/// Builds the read-only data context of a workflow execution: nested dictionaries keyed like <c>lead.email</c>,
/// <c>customer.primaryEmail</c>, <c>contract.ownerUserId</c>, <c>owner.fullName</c>, <c>event.payload.daysRemaining</c>,
/// plus flat aliases used by message templates (<c>fullName</c>, <c>contractCode</c>, <c>customerName</c>, ...) and
/// <c>marketingConsent</c> of the addressed person.
/// </summary>
public sealed class EntityContextLoader
{
    private static string Lang => "vi";

    public async Task<Dictionary<string, object?>> LoadAsync(IDbConnection conn, string entityType, long entityId, DomainEventEnvelope? evt,
        CancellationToken ct)
    {
        var ctx = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        switch (entityType)
        {
            case EntityTypes.Lead: await LoadLeadAsync(conn, entityId, ctx, ct); break;
            case EntityTypes.Customer:
                var c = await Customer(conn, entityId, ct) ?? throw NotFound(entityType, entityId);
                ctx["customer"] = c;
                await AddContactAsync(conn, ctx, null, entityId, ct);
                await AddOwnerAsync(conn, ctx, c["ownerUserId"], ct);
                break;
            case EntityTypes.Contact:
                var ct0 = await Row(conn, @"SELECT Id, CustomerId, FullName, Title, ContactRole, Phone, Email, IsPrimary, MarketingConsent
FROM crm.Contacts WHERE Id=@id AND IsDeleted=0", entityId, ct) ?? throw NotFound(entityType, entityId);
                ctx["contact"] = ct0;
                ctx["fullName"] = ct0["fullName"];
                ctx["contactName"] = ct0["fullName"];
                ctx["marketingConsent"] = ct0["marketingConsent"];
                if (ct0["customerId"] is long contactCustomerId && await Customer(conn, contactCustomerId, ct) is { } cc)
                {
                    ctx["customer"] = cc;
                    await AddOwnerAsync(conn, ctx, cc["ownerUserId"], ct);
                }
                break;
            case EntityTypes.Opportunity: await LoadOpportunityAsync(conn, entityId, ctx, ct); break;
            case EntityTypes.Quotation: await LoadQuotationAsync(conn, entityId, ctx, ct); break;
            case EntityTypes.Contract: await LoadContractAsync(conn, entityId, ctx, ct); break;
            case EntityTypes.Payment: await LoadPaymentAsync(conn, entityId, ctx, ct); break;
            case EntityTypes.PaymentSchedule: await LoadScheduleAsync(conn, entityId, ctx, ct); break;
            case EntityTypes.Task:
                var t = await Row(conn, @"SELECT Id, Title, Description, TaskType, EntityType, EntityId, AssigneeUserId, DueAt, Priority, Status, CreatedAt
FROM crm.Tasks WHERE Id=@id AND IsDeleted=0", entityId, ct) ?? throw NotFound(entityType, entityId);
                ctx["task"] = t;
                ctx["taskTitle"] = t["title"];
                ctx["dueAt"] = FormatDateTime(t["dueAt"]);
                await AddOwnerAsync(conn, ctx, t["assigneeUserId"], ct);
                break;
            case EntityTypes.Project:
                var pj = await Row(conn, @"SELECT Id, Code, Name, CustomerId, ContractId, ProductLine, Status, StartDate, PlannedEndDate, ActualEndDate,
    ProjectManagerId, ProgressPercent, HealthStatus, CreatedAt FROM prj.Projects WHERE Id=@id AND IsDeleted=0", entityId, ct) ?? throw NotFound(entityType, entityId);
                ctx["project"] = pj;
                ctx["projectCode"] = pj["code"];
                ctx["projectName"] = pj["name"];
                ctx["plannedEndDate"] = FormatDate(pj["plannedEndDate"]);
                await AddCustomerAsync(conn, ctx, pj["customerId"], null, ct);
                await AddOwnerAsync(conn, ctx, pj["projectManagerId"], ct);
                break;
            case EntityTypes.Ticket:
                var tk = await Row(conn, @"SELECT Id, Code, CustomerId, ContractId, ProjectId, ProductLine, TicketType, Title, Impact, Priority, Status, Channel,
    AssigneeUserId, FirstResponseDueAt, ResolutionDueAt, ScopeDecision, ReopenCount, CreatedAt FROM sup.Tickets WHERE Id=@id AND IsDeleted=0", entityId, ct)
                    ?? throw NotFound(entityType, entityId);
                ctx["ticket"] = tk;
                ctx["ticketCode"] = tk["code"];
                ctx["ticketTitle"] = tk["title"];
                ctx["resolutionDueAt"] = FormatDateTime(tk["resolutionDueAt"]);
                await AddCustomerAsync(conn, ctx, tk["customerId"], null, ct);
                await AddOwnerAsync(conn, ctx, tk["assigneeUserId"], ct);
                break;
            case EntityTypes.ChangeRequest:
                var cr = await Row(conn, @"SELECT Id, Code, TicketId, CustomerId, ProjectId, Title, EstimatedEffortDays, EstimatedCost, IsBillable, Status, CreatedAt
FROM sup.ChangeRequests WHERE Id=@id AND IsDeleted=0", entityId, ct) ?? throw NotFound(entityType, entityId);
                ctx["changeRequest"] = cr;
                ctx["changeRequestCode"] = cr["code"];
                await AddCustomerAsync(conn, ctx, cr["customerId"], null, ct);
                break;
            case EntityTypes.Campaign: await LoadCampaignAsync(conn, entityId, evt, ctx, ct); break;
        }
        if (evt is not null) AddEvent(ctx, evt);
        if (ctx.TryGetValue("customer", out var cust) && cust is Dictionary<string, object?> cd)
        {
            ctx.TryAdd("customerName", cd["name"]);
            if (cd["id"] is long optInCustomerId) ctx["optIn"] = await LoadOptInAsync(conn, optInCustomerId, ct);
        }
        return ctx;
    }

    /// <summary>
    /// Zalo / SMS notice opt-in of the customer's contacts (mkt.ContactReminderPreferences), one entry per kind:
    /// <c>optIn.appointment</c>, <c>optIn.payment</c>, <c>optIn.service</c> (contract / deployment / support / renewal / care notices).
    /// Each is the first opted-in contact (primary first) with a valid Vietnamese mobile: <c>{contactId, contactName, phone (84…), channel,
    /// zalo, sms}</c> (zalo = channel ZALO or ZALO_THEN_SMS, sms = SMS or ZALO_THEN_SMS); null when nobody opted in. Workflows gate
    /// customer Zalo / SMS notices with a condition on <c>optIn.&lt;kind&gt;.phone exists</c>.
    /// </summary>
    public static async Task<Dictionary<string, object?>> LoadOptInAsync(IDbConnection conn, long customerId, CancellationToken ct)
    {
        var rows = (await conn.QueryAsync<(long ContactId, string FullName, string? Phone, string? ContactPhone, string Channel, bool Appointment, bool Payment, bool Service)>(
            new CommandDefinition(@"SELECT ct.Id, ct.FullName, p.Phone, ct.Phone, p.Channel, p.AppointmentReminders, p.PaymentReminders, p.ServiceNotices
FROM mkt.ContactReminderPreferences p JOIN crm.Contacts ct ON ct.Id = p.ContactId AND ct.IsDeleted = 0
WHERE ct.CustomerId = @customerId AND (p.AppointmentReminders = 1 OR p.PaymentReminders = 1 OR p.ServiceNotices = 1)
ORDER BY ct.IsPrimary DESC, ct.Id", new { customerId }, cancellationToken: ct))).ToList();
        Dictionary<string, object?>? Pick(Func<(long ContactId, string FullName, string? Phone, string? ContactPhone, string Channel, bool Appointment, bool Payment, bool Service), bool> kind)
        {
            foreach (var r in rows.Where(kind))
            {
                if (Core.Messaging.RecipientNormalizer.NormalizeVnPhone(r.Phone ?? r.ContactPhone ?? "") is not { } phone) continue;
                return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["contactId"] = r.ContactId, ["contactName"] = r.FullName, ["phone"] = phone, ["channel"] = r.Channel,
                    ["zalo"] = r.Channel is "ZALO" or "ZALO_THEN_SMS", ["sms"] = r.Channel is "SMS" or "ZALO_THEN_SMS",
                };
            }
            return null;
        }
        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["appointment"] = Pick(r => r.Appointment), ["payment"] = Pick(r => r.Payment), ["service"] = Pick(r => r.Service),
        };
    }

    private static readonly Dictionary<string, string> StatusLabelsVi = new(StringComparer.OrdinalIgnoreCase)
    {
        // project lifecycle
        ["PENDING"] = "Chờ triển khai", ["KICKOFF"] = "Khởi động dự án", ["SURVEY"] = "Khảo sát", ["BUSINESS_ANALYSIS"] = "Phân tích nghiệp vụ",
        ["SOLUTION_DESIGN"] = "Thiết kế giải pháp", ["CONFIGURATION"] = "Cấu hình hệ thống", ["CUSTOM_DEVELOPMENT"] = "Phát triển tùy chỉnh",
        ["INTEGRATION"] = "Tích hợp", ["DATA_MIGRATION"] = "Chuyển đổi dữ liệu", ["TESTING"] = "Kiểm thử", ["TRAINING"] = "Đào tạo",
        ["UAT"] = "Kiểm thử chấp nhận (UAT)", ["ACCEPTANCE"] = "Nghiệm thu", ["GO_LIVE"] = "Vận hành chính thức", ["WARRANTY"] = "Bảo hành",
        ["COMPLETED"] = "Hoàn thành", ["ON_HOLD"] = "Tạm dừng", ["CANCELLED"] = "Đã hủy",
        // ticket
        ["NEW"] = "Mới tiếp nhận", ["ACKNOWLEDGED"] = "Đã tiếp nhận", ["ANALYZING"] = "Đang phân tích", ["WAITING_CUSTOMER"] = "Chờ khách hàng phản hồi",
        ["IN_PROGRESS"] = "Đang xử lý", ["WAITING_TEST"] = "Chờ kiểm tra", ["RESOLVED"] = "Đã xử lý xong", ["WAITING_CONFIRMATION"] = "Chờ khách hàng xác nhận",
        ["CLOSED"] = "Đã đóng",
    };

    /// <summary>Customer-facing Vietnamese label of a project / ticket status (the code itself when unknown).</summary>
    public static string StatusLabel(string? code) => code is null ? "" : StatusLabelsVi.GetValueOrDefault(code, code);

    private static NotFoundException NotFound(string type, long id) => new(type, id);

    public static void AddEvent(Dictionary<string, object?> ctx, DomainEventEnvelope evt)
    {
        JsonElement? payload = null;
        if (!string.IsNullOrWhiteSpace(evt.PayloadJson))
        {
            using var doc = JsonDocument.Parse(evt.PayloadJson);
            payload = doc.RootElement.Clone();
        }
        ctx["event"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = evt.Id, ["type"] = evt.EventType, ["entityType"] = evt.EntityType, ["entityId"] = evt.EntityId,
            ["actorUserId"] = evt.ActorUserId, ["depth"] = evt.CausationDepth, ["occurredAt"] = evt.OccurredAt, ["payload"] = payload
        };
        // flat aliases of top-level payload values (daysRemaining, daysOverdue, bucket ...) for templates and conditions
        if (payload is { ValueKind: JsonValueKind.Object } p)
        {
            foreach (var prop in p.EnumerateObject())
                if (prop.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) ctx.TryAdd(prop.Name, prop.Value);
            // customer-facing labels for status changes (project.status_changed, ticket.status_changed) and the service end date of renewal reminders
            if (p.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.String) ctx["statusLabel"] = StatusLabel(to.GetString());
            if (p.TryGetProperty("endDate", out var end) && end.ValueKind == JsonValueKind.String
                && DateTime.TryParseExact(end.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var endDate))
                ctx["serviceEndDate"] = endDate.ToString("dd/MM/yyyy");
        }
    }

    // ---------------------------------------------------------------------------------------------
    private async Task LoadLeadAsync(IDbConnection conn, long id, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var l = await Row(conn, @"SELECT l.Id, l.Code, l.FullName, l.Phone, l.Email, l.JobTitle, l.CompanyName, l.TaxCode, l.Industry, l.CompanySize,
    l.EmployeeCount, l.Province, l.Website, l.ProductLine, l.ProductId, p.Name AS ProductName, l.Needs, l.Message, l.Budget, l.RequestType,
    l.SourceChannel, l.SourceWebsite, l.UtmSource, l.UtmMedium, l.UtmCampaign, l.MarketingConsent, l.Status, l.Score, l.Grade, l.Priority,
    l.OwnerUserId, l.CustomerId, l.ContactId, l.RegisteredAt, l.LastActivityAt, l.CreatedAt
FROM crm.Leads l LEFT JOIN crm.Products p ON p.Id = l.ProductId WHERE l.Id=@id AND l.IsDeleted=0", id, ct) ?? throw NotFound(EntityTypes.Lead, id);
        ctx["lead"] = l;
        ctx["fullName"] = l["fullName"];
        ctx["leadCode"] = l["code"];
        ctx["email"] = l["email"];
        ctx["phone"] = l["phone"];
        ctx["companyName"] = l["companyName"];
        ctx["productName"] = l["productName"] as string ?? ProductLines.DisplayName(l["productLine"] as string);
        ctx["requestTypeLabel"] = RequestTypes.Label(l["requestType"] as string ?? RequestTypes.Lead, Lang);
        ctx["marketingConsent"] = l["marketingConsent"];
        if (l["customerId"] is long cid && await Customer(conn, cid, ct) is { } c) ctx["customer"] = c;
        await AddOwnerAsync(conn, ctx, l["ownerUserId"], ct);
    }

    /// <summary>
    /// CAMPAIGN events (campaign.sent, campaign.link_clicked) concern one recipient: the campaign is the entity, and the recipient's
    /// lead (payload leadId) or contact/customer (payload contactId/customerId) is loaded so workflows can score the lead, assign tasks
    /// to its owner or message the person.
    /// </summary>
    private async Task LoadCampaignAsync(IDbConnection conn, long id, DomainEventEnvelope? evt, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var cp = await Row(conn, @"SELECT Id, Code, Name, Objective, Channel, Status, OwnerUserId, StartedAt, CompletedAt FROM mkt.Campaigns WHERE Id=@id AND IsDeleted=0",
            id, ct) ?? throw NotFound(EntityTypes.Campaign, id);
        ctx["campaign"] = cp;
        ctx["campaignName"] = cp["name"];
        ctx["campaignCode"] = cp["code"];
        long? P(string name)
        {
            if (string.IsNullOrWhiteSpace(evt?.PayloadJson)) return null;
            using var doc = JsonDocument.Parse(evt.PayloadJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetInt64() : null;
        }
        if (P("leadId") is { } leadId)
        {
            await LoadLeadAsync(conn, leadId, ctx, ct);
            return;
        }
        if (P("customerId") is { } customerId) await AddCustomerAsync(conn, ctx, customerId, P("contactId"), ct);
        else if (P("contactId") is { } contactId && await Row(conn, @"SELECT Id, CustomerId, FullName, Title, ContactRole, Phone, Email, IsPrimary, MarketingConsent
FROM crm.Contacts WHERE Id=@id AND IsDeleted=0", contactId, ct) is { } contact)
        {
            ctx["contact"] = contact;
            ctx["marketingConsent"] = contact["marketingConsent"];
        }
        if (ctx.TryGetValue("contact", out var cObj) && cObj is Dictionary<string, object?> cd) ctx.TryAdd("fullName", cd["fullName"]);
        var ownerId = ctx.TryGetValue("customer", out var cuObj) && cuObj is Dictionary<string, object?> cud ? cud["ownerUserId"] : cp["ownerUserId"];
        await AddOwnerAsync(conn, ctx, ownerId ?? cp["ownerUserId"], ct);
    }

    private async Task LoadOpportunityAsync(IDbConnection conn, long id, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var o = await Row(conn, @"SELECT o.Id, o.Code, o.Name, o.CustomerId, o.ContactId, o.LeadId, o.ProductId, p.Name AS ProductName, p.ProductLine,
    o.Stage, o.EstimatedValue, o.Currency, o.Probability, o.ExpectedCloseDate, o.OwnerUserId, o.LastActivityAt, o.CreatedAt, o.UpdatedAt
FROM crm.Opportunities o LEFT JOIN crm.Products p ON p.Id=o.ProductId WHERE o.Id=@id AND o.IsDeleted=0", id, ct) ?? throw NotFound(EntityTypes.Opportunity, id);
        ctx["opportunity"] = o;
        ctx["opportunityCode"] = o["code"];
        ctx["opportunityName"] = o["name"];
        ctx["productName"] = o["productName"];
        await AddCustomerAsync(conn, ctx, o["customerId"], o["contactId"], ct);
        await AddOwnerAsync(conn, ctx, o["ownerUserId"], ct);
    }

    private async Task LoadQuotationAsync(IDbConnection conn, long id, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var q = await Row(conn, @"SELECT Id, Code, VersionNo, CustomerId, ContactId, OpportunityId, QuotationType, Title, Status, Currency, IssueDate,
    ValidUntil, SubTotal, VatAmount, TotalAmount, OwnerUserId, SentAt, CreatedAt
FROM sales.Quotations WHERE Id=@id AND IsDeleted=0", id, ct) ?? throw NotFound(EntityTypes.Quotation, id);
        ctx["quotation"] = q;
        ctx["quotationCode"] = q["code"];
        ctx["quotationTitle"] = q["title"];
        ctx["totalAmount"] = q["totalAmount"];
        ctx["currency"] = q["currency"];
        ctx["validUntil"] = FormatDate(q["validUntil"]);
        if (q["opportunityId"] is long oid)
            ctx["opportunity"] = await Row(conn, "SELECT Id, Code, Name, Stage, OwnerUserId FROM crm.Opportunities WHERE Id=@id", oid, ct);
        await AddCustomerAsync(conn, ctx, q["customerId"], q["contactId"], ct);
        await AddOwnerAsync(conn, ctx, q["ownerUserId"], ct);
    }

    private const string ContractColumns = @"Id, Code, ContractNumber, ContractType, CustomerId, OpportunityId, QuotationId, Title, Currency, TotalAmount,
    StartDate, EndDate, WarrantyMonths, WarrantyEndDate, MaintenanceStartDate, MaintenanceEndDate, Status, SignedAt, OwnerUserId, CreatedAt,
    DeploymentReadyAt, DeploymentConditionLostAt";

    private async Task<Dictionary<string, object?>> AddContractAsync(IDbConnection conn, Dictionary<string, object?> ctx, long id, CancellationToken ct)
    {
        var k = await Row(conn, $"SELECT {ContractColumns} FROM sales.Contracts WHERE Id=@id AND IsDeleted=0", id, ct) ?? throw NotFound(EntityTypes.Contract, id);
        ctx["contract"] = k;
        ctx["contractCode"] = k["contractNumber"] as string ?? k["code"];
        ctx["contractTitle"] = k["title"];
        ctx["currency"] = k["currency"];
        ctx["maintenanceEndDate"] = FormatDate(k["maintenanceEndDate"]);
        ctx["warrantyEndDate"] = FormatDate(k["warrantyEndDate"]);
        ctx["endDate"] = FormatDate(k["endDate"]);
        await AddCustomerAsync(conn, ctx, k["customerId"], null, ct);
        await AddOwnerAsync(conn, ctx, k["ownerUserId"], ct);
        return k;
    }

    private async Task LoadContractAsync(IDbConnection conn, long id, Dictionary<string, object?> ctx, CancellationToken ct) =>
        await AddContractAsync(conn, ctx, id, ct);

    private async Task LoadPaymentAsync(IDbConnection conn, long id, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var p = await Row(conn, @"SELECT p.Id, p.Code, p.ContractId, p.PaymentScheduleId, ps.Name AS InstallmentName, p.CustomerId, p.Amount, p.RefundedAmount, p.Currency,
    p.PaidAt, p.Method, p.ReferenceNo, p.Source, p.Status, p.ConfirmedAt
FROM sales.Payments p LEFT JOIN sales.PaymentSchedules ps ON ps.Id = p.PaymentScheduleId WHERE p.Id=@id AND p.IsDeleted=0", id, ct)
            ?? throw NotFound(EntityTypes.Payment, id);
        await AddContractAsync(conn, ctx, (long)p["contractId"]!, ct);
        ctx["payment"] = p;
        ctx["paymentCode"] = p["code"];
        ctx["amount"] = p["amount"];
        ctx["currency"] = p["currency"];
        ctx["installmentName"] = p["installmentName"] ?? "";
        ctx["paidAt"] = FormatDate(p["paidAt"]);
    }

    private async Task LoadScheduleAsync(IDbConnection conn, long id, Dictionary<string, object?> ctx, CancellationToken ct)
    {
        var s = await Row(conn, @"SELECT Id, ContractId, InstallmentNo, Name AS InstallmentName, Amount, PaidAmount, Amount - PaidAmount AS RemainingAmount,
    DueDate, Status FROM sales.PaymentSchedules WHERE Id=@id", id, ct) ?? throw NotFound(EntityTypes.PaymentSchedule, id);
        await AddContractAsync(conn, ctx, (long)s["contractId"]!, ct);
        ctx["receivable"] = s;
        ctx["installmentName"] = s["installmentName"];
        ctx["remainingAmount"] = s["remainingAmount"];
        ctx["amount"] = s["amount"];
        ctx["dueDate"] = FormatDate(s["dueDate"]);
    }

    private async Task AddCustomerAsync(IDbConnection conn, Dictionary<string, object?> ctx, object? customerId, object? contactId, CancellationToken ct)
    {
        if (customerId is not long cid) return;
        var c = await Customer(conn, cid, ct);
        if (c is null) return;
        ctx["customer"] = c;
        await AddContactAsync(conn, ctx, contactId as long?, cid, ct);
    }

    /// <summary>Adds "contact" (given contact or the primary contact) and marketingConsent of that contact.</summary>
    private static async Task AddContactAsync(IDbConnection conn, Dictionary<string, object?> ctx, long? contactId, long customerId, CancellationToken ct)
    {
        var contact = await conn.QueryFirstOrDefaultAsync(new CommandDefinition(@"
SELECT TOP 1 Id, CustomerId, FullName, Title, ContactRole, Phone, Email, IsPrimary, MarketingConsent FROM crm.Contacts
WHERE IsDeleted=0 AND ((@contactId IS NOT NULL AND Id=@contactId) OR (@contactId IS NULL AND CustomerId=@customerId))
ORDER BY IsPrimary DESC, Id", new { contactId, customerId }, cancellationToken: ct));
        if (contact is null) { ctx.TryAdd("marketingConsent", false); return; }
        var d = ToDict(contact);
        ctx["contact"] = d;
        ctx.TryAdd("marketingConsent", d["marketingConsent"]);
    }

    private static Task<Dictionary<string, object?>?> Customer(IDbConnection conn, long id, CancellationToken ct) => Row(conn, @"
SELECT c.Id, c.Code, c.Name, c.TaxCode, c.Industry, c.CompanySize, c.Website, c.Phone, c.Email, c.Address, c.Province, c.Status, c.OwnerUserId,
    COALESCE((SELECT TOP 1 ct.Email FROM crm.Contacts ct WHERE ct.CustomerId=c.Id AND ct.IsDeleted=0 AND ct.Email IS NOT NULL ORDER BY ct.IsPrimary DESC, ct.Id), c.Email) AS PrimaryEmail,
    COALESCE((SELECT TOP 1 ct.Phone FROM crm.Contacts ct WHERE ct.CustomerId=c.Id AND ct.IsDeleted=0 AND ct.Phone IS NOT NULL ORDER BY ct.IsPrimary DESC, ct.Id), c.Phone) AS PrimaryPhone
FROM crm.Customers c WHERE c.Id=@id AND c.IsDeleted=0", id, ct);

    private static async Task AddOwnerAsync(IDbConnection conn, Dictionary<string, object?> ctx, object? ownerId, CancellationToken ct)
    {
        if (ownerId is not long uid) return;
        var u = await Row(conn, "SELECT Id, FullName, Email, Phone, Title, DepartmentId FROM sec.Users WHERE Id=@id AND IsDeleted=0", uid, ct);
        if (u is not null) { ctx["owner"] = u; ctx["ownerName"] = u["fullName"]; }
    }

    private static async Task<Dictionary<string, object?>?> Row(IDbConnection conn, string sql, long id, CancellationToken ct)
    {
        var r = await conn.QueryFirstOrDefaultAsync(new CommandDefinition(sql, new { id }, cancellationToken: ct));
        return r is null ? null : ToDict(r);
    }

    private static Dictionary<string, object?> ToDict(object row)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in (IDictionary<string, object?>)row) d[char.ToLowerInvariant(kv.Key[0]) + kv.Key[1..]] = kv.Value;
        return d;
    }

    public static string? FormatDate(object? v) => v is DateTime d ? d.ToString("dd/MM/yyyy") : null;
    public static string? FormatDateTime(object? v) => v is DateTime d ? d.ToString("dd/MM/yyyy HH:mm") : null;
}
