using System.Text.Json;
using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Marketing;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Infrastructure.Sales;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>propose_ticket_reply: a reply (public to the customer, or internal note) on a ticket; posted only after a human confirms.</summary>
public sealed class ProposeTicketReplyTool : ProposalToolBase
{
    private readonly SupportService _support;
    public ProposeTicketReplyTool(AgentActionService actions, SupportService support) : base(actions) => _support = support;
    public override string Name => "propose_ticket_reply";
    public override string Description =>
        "PROPOSE a reply on a support TICKET (isInternal=false: visible to the customer in the portal; true: internal note). Base the content only " +
        "on the ticket, similar resolved tickets and KB articles returned by the tools, and cite them in the reason. Posted only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"ticketId":{"type":"integer"},"body":{"type":"string"},"isInternal":{"type":"boolean"},
    """ + ReasonProp + """
     },"required":["ticketId","body","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("ticketId");
        dynamic r = await _support.GetAsync(id, ct);
        var t = (IDictionary<string, object?>)r.ticket;
        var code = t["Code"]?.ToString();
        if (Equals(t["Status"], TicketStatuses.Closed)) throw new ToolArgumentException($"Ticket {code} is CLOSED; it must be reopened before replying.");
        var body = a.RequiredString("body", 8000);
        var isInternal = a.Bool("isInternal") ?? false;
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.TicketReply, "TICKET", id, code,
            $"{(isInternal ? "Ghi chú nội bộ" : "Phản hồi khách hàng")} ticket {code}", a.RequiredString("reason", 1000),
            new TicketReplyPayload(id, code, body, isInternal)), ctx, ct);
    }
}

/// <summary>propose_assign_ticket: assign a ticket to an active staff user (e.g. the top suggest_ticket_assignee candidate).</summary>
public sealed class ProposeAssignTicketTool : ProposalToolBase
{
    private readonly SupportService _support;
    private readonly IDbConnectionFactory _db;
    public ProposeAssignTicketTool(AgentActionService actions, SupportService support, IDbConnectionFactory db) : base(actions) { _support = support; _db = db; }
    public override string Name => "propose_assign_ticket";
    public override string Description => "PROPOSE assigning a support TICKET to an active staff user (see suggest_ticket_assignee). Applied only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"ticketId":{"type":"integer"},"assigneeUserId":{"type":"integer"},
    """ + ReasonProp + """
     },"required":["ticketId","assigneeUserId","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("ticketId");
        dynamic r = await _support.GetAsync(id, ct);
        var t = (IDictionary<string, object?>)r.ticket;
        var code = t["Code"]?.ToString();
        var assignee = a.RequiredLong("assigneeUserId");
        if (t["AssigneeUserId"] is long cur && cur == assignee) throw new ToolArgumentException($"Ticket {code} is already assigned to this user.");
        await using var c = await _db.OpenAsync(ct);
        var name = await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT FullName FROM sec.Users WHERE Id=@assignee AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'", new { assignee }, cancellationToken: ct))
            ?? throw new ToolArgumentException($"User {assignee} is not an active staff user.");
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.TicketAssign, "TICKET", id, code, $"Giao ticket {code} cho {name}", a.RequiredString("reason", 1000),
            new TicketAssignPayload(id, code, t["AssigneeUserId"] as long?, t["AssigneeName"]?.ToString(), assignee, name)), ctx, ct);
    }
}

/// <summary>
/// propose_quotation_draft: a DRAFT quotation for a customer (optionally an opportunity) with catalogue products. Prices are never given by
/// the model: each line must have an active price-list entry (shown in the preview) and is priced again by the quotation service on confirmation.
/// </summary>
public sealed class ProposeQuotationDraftTool : ProposalToolBase
{
    private readonly IProductCatalogService _catalog;
    private readonly OpportunityService _opps;
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    public ProposeQuotationDraftTool(AgentActionService actions, IProductCatalogService catalog, OpportunityService opps, IDbConnectionFactory db, IClock clock)
        : base(actions) { _catalog = catalog; _opps = opps; _db = db; _clock = clock; }

    public override string Name => "propose_quotation_draft";
    public override string Description =>
        "PROPOSE a DRAFT quotation for a customer (and optionally its opportunity) with catalogue products/modules (see product_recommendations). " +
        "Give productId, optional moduleId, itemType, quantity and vatPercent per line (vatPercent as stated by the user, 0 for VAT-exempt software " +
        "licences); never give prices: every line is priced from the active price list, and a line without an active price is refused. The quotation " +
        "is created as DRAFT only after confirmation; approval and sending stay manual.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "customerId":{"type":"integer"},"opportunityId":{"type":"integer"},"contactId":{"type":"integer"},"title":{"type":"string"},
      "quotationType":{"type":"string","enum":["NEW","RENEWAL","UPGRADE","CHANGE_REQUEST"]},"currency":{"type":"string","description":"ISO code, default VND"},
      "validUntil":{"type":"string","description":"yyyy-MM-dd"},"notes":{"type":"string"},
      "items":{"type":"array","minItems":1,"maxItems":30,"items":{"type":"object","properties":{
        "productId":{"type":"integer"},"moduleId":{"type":"integer"},
        "itemType":{"type":"string","enum":["LICENSE","IMPLEMENTATION","CUSTOMIZATION","INTEGRATION","TRAINING","MAINTENANCE","UPGRADE","HOSTING","OTHER"]},
        "quantity":{"type":"number","exclusiveMinimum":0},"vatPercent":{"type":"number","minimum":0,"maximum":100},
        "description":{"type":"string"},"phase":{"type":"string"}},
        "required":["productId","itemType","quantity","vatPercent"],"additionalProperties":false}},
    """ + ReasonProp + """
     },"required":["customerId","title","items","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var customerId = a.RequiredLong("customerId");
        var (custCode, custName) = await Actions.EnsureVisibleAsync("CUSTOMER", customerId, ct);
        var oppId = a.Long("opportunityId");
        if (oppId is not null)
        {
            var o = await _opps.GetAsync(oppId.Value, ct);
            if (o.CustomerId != customerId) throw new ToolArgumentException($"Opportunity {o.Code} belongs to another customer.");
        }
        var contactId = a.Long("contactId");
        if (contactId is not null)
        {
            await using var c0 = await _db.OpenAsync(ct);
            if (await c0.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM crm.Contacts WHERE Id=@contactId AND CustomerId=@customerId AND IsDeleted=0",
                    new { contactId, customerId }, cancellationToken: ct)) == 0)
                throw new ToolArgumentException($"Contact {contactId} is not a contact of this customer.");
        }
        var currency = (a.String("currency", 3) ?? "VND").ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)) throw new ToolArgumentException("currency must be an ISO 4217 code.");
        var today = VietnamTime.Today(_clock);
        var validUntil = a.Date("validUntil")?.Date;
        if (validUntil is not null && validUntil < today) throw new ToolArgumentException("validUntil must not be in the past.");
        if (!a.Raw.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() is 0 or > 30)
            throw new ToolArgumentException("'items' must be an array of 1 to 30 lines.");
        var lines = new List<QuotationDraftLine>();
        var i = 0;
        foreach (var el in arr.EnumerateArray())
        {
            var it = new ToolArgs(el);
            var productId = it.RequiredLong("productId");
            var moduleId = it.Long("moduleId");
            var itemType = it.RequiredCode("itemType", SalesItemTypes.All);
            var qty = Decimal(el, "quantity") ?? throw new ToolArgumentException($"items[{i}].quantity is required.");
            var vat = Decimal(el, "vatPercent") ?? throw new ToolArgumentException($"items[{i}].vatPercent is required.");
            if (qty <= 0 || qty > 1_000_000) throw new ToolArgumentException($"items[{i}].quantity must be between 0 and 1,000,000.");
            if (vat is < 0 or > 100) throw new ToolArgumentException($"items[{i}].vatPercent must be between 0 and 100.");
            ProductDto product;
            try { product = await _catalog.GetProductAsync(productId, ct); }
            catch (NotFoundException) { throw new ToolArgumentException($"items[{i}]: product {productId} does not exist."); }
            if (!product.IsActive) throw new ToolArgumentException($"items[{i}]: product {product.Code} is inactive.");
            var module = moduleId is null ? null : product.Modules?.FirstOrDefault(m => m.Id == moduleId)
                ?? throw new ToolArgumentException($"items[{i}]: module {moduleId} is not a module of product {product.Code}.");
            PriceLookupResult price;
            try { price = await _catalog.LookupPriceAsync(productId, moduleId, itemType, currency, today, ct); }
            catch (NotFoundException)
            {
                throw new ToolArgumentException($"items[{i}]: no active {currency} price-list entry for {product.Code}{(module is null ? "" : "/" + module.Code)} {itemType}; " +
                                                "the line cannot be priced, ask a user to quote it manually.");
            }
            lines.Add(new QuotationDraftLine(productId, product.Name, moduleId, module?.Name, itemType, qty, price.Unit, price.UnitPrice, vat,
                it.String("description", 1000), it.String("phase", 100)));
            i++;
        }
        var subTotal = Math.Round(lines.Sum(l => l.Quantity * l.PreviewUnitPrice), 2);
        var title = a.RequiredString("title", 300);
        var payload = new QuotationDraftPayload(customerId, custName, oppId, contactId, a.Code("quotationType", QuotationTypes.All) ?? QuotationTypes.New, title,
            currency, validUntil, a.String("notes", 4000), lines, subTotal);
        var result = await ProposeAsync(new ProposalDraft(AgentActionTypes.QuotationDraft, "CUSTOMER", customerId, custCode, $"Báo giá nháp: {title}",
            a.RequiredString("reason", 1000), payload), ctx, ct);
        return result with
        {
            Data = new { proposal = result.Data, preview = new { lines = lines.Select(l => new { l.ProductName, l.ModuleName, l.ItemType, l.Quantity, l.Unit, unitPrice = l.PreviewUnitPrice, l.VatPercent }), subTotalBeforeVatAndDiscount = subTotal, currency } }
        };
    }

    private static decimal? Decimal(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d
        : el.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.String && decimal.TryParse(s.GetString(), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var p) ? p
        : el.TryGetProperty(name, out var x) && x.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? throw new ToolArgumentException($"'{name}' must be a number.") : null;
}

/// <summary>propose_campaign_draft: a DRAFT e-mail/SMS campaign from an active template and a saved segment. Approval, audience and schedule stay manual.</summary>
public sealed class ProposeCampaignDraftTool : ProposalToolBase
{
    private readonly IDbConnectionFactory _db;
    public ProposeCampaignDraftTool(AgentActionService actions, IDbConnectionFactory db) : base(actions) => _db = db;
    public override string Name => "propose_campaign_draft";
    public override string Description =>
        "PROPOSE creating a DRAFT marketing campaign (EMAIL or SMS) from an active template (list_message_templates) and a saved segment " +
        "(marketing_segments). Nothing is sent: after confirmation the campaign exists as DRAFT; building the audience, approval and scheduling " +
        "remain manual steps of authorised users.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"name":{"type":"string"},"objective":{"type":"string"},"channel":{"type":"string","enum":["EMAIL","SMS"]},
      "templateCode":{"type":"string"},"language":{"type":"string","enum":["vi","en"]},"segmentId":{"type":"integer"},
      "budget":{"type":"number","minimum":0},"currency":{"type":"string"},
    """ + ReasonProp + """
     },"required":["name","channel","templateCode","segmentId","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var name = a.RequiredString("name", 200);
        var channel = a.RequiredCode("channel", new[] { Channels.Email, Channels.Sms });
        var code = a.RequiredString("templateCode", 100).ToUpperInvariant();
        var lang = a.String("language", 5) ?? "vi";
        var segmentId = a.RequiredLong("segmentId");
        decimal? budget = null;
        if (a.Raw.TryGetProperty("budget", out var b) && b.ValueKind == JsonValueKind.Number)
        {
            budget = b.GetDecimal();
            if (budget < 0) throw new ToolArgumentException("budget must be >= 0.");
        }
        var currency = (a.String("currency", 3) ?? "VND").ToUpperInvariant();
        await using var c = await _db.OpenAsync(ct);
        var template = await c.QuerySingleOrDefaultAsync<(long Id, string Code)>(new CommandDefinition(@"
SELECT Id, Code FROM mkt.MessageTemplates WHERE Code=@code AND Channel=@channel AND Language=@lang AND IsActive=1 AND IsDeleted=0",
            new { code, channel, lang }, cancellationToken: ct));
        if (template.Id == 0) throw new ToolArgumentException($"No active {channel} template '{code}' ({lang}). Use list_message_templates.");
        var segment = await c.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Name FROM mkt.Segments WHERE Id=@segmentId AND IsDeleted=0",
            new { segmentId }, cancellationToken: ct)) ?? throw new ToolArgumentException($"Segment {segmentId} does not exist. Use marketing_segments.");
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.CampaignDraft, "CAMPAIGN", 0, null, $"Chiến dịch nháp: {name}", a.RequiredString("reason", 1000),
            new CampaignDraftPayload(name, a.String("objective", 1000), channel, template.Id, template.Code, lang, segmentId, segment, budget, currency)), ctx, ct);
    }
}

/// <summary>propose_template_draft: generated e-mail / SMS content stored as an INACTIVE template draft after confirmation.</summary>
public sealed class ProposeTemplateDraftTool : ProposalToolBase
{
    private readonly IDbConnectionFactory _db;
    public ProposeTemplateDraftTool(AgentActionService actions, IDbConnectionFactory db) : base(actions) => _db = db;
    public override string Name => "propose_template_draft";
    public override string Description =>
        "PROPOSE new e-mail or SMS content as a message template DRAFT (stored INACTIVE after confirmation; a user with messaging.manage reviews and " +
        "activates it). Use {{fullName}}, {{companyName}} and other {{placeholders}} for recipient data instead of real names; do not state prices, " +
        "discounts or figures that no tool returned. Zalo ZNS templates need an approved provider template and cannot be drafted.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"code":{"type":"string","description":"A-Z, 0-9, underscore; 3-80 chars"},"channel":{"type":"string","enum":["EMAIL","SMS"]},
      "purpose":{"type":"string","enum":["MARKETING","TRANSACTIONAL"]},"language":{"type":"string","enum":["vi","en"]},"name":{"type":"string"},
      "subject":{"type":"string"},"body":{"type":"string"},
      "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},
    """ + ReasonProp + """
     },"required":["code","channel","purpose","name","body","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Marketing, AgentTypes.Sales };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var input = new TemplateInput
        {
            Code = a.RequiredString("code", 80), Channel = a.RequiredCode("channel", new[] { Channels.Email, Channels.Sms }),
            Purpose = a.RequiredCode("purpose", MessagePurposes.All), Language = a.String("language", 5) ?? "vi", Name = a.RequiredString("name", 200),
            Subject = a.String("subject", 300), Body = a.RequiredString("body", 20_000), ProductLine = a.Code("productLine", ProductLines.All), IsActive = false
        };
        try { MessagingAdminService.ValidateTemplate(input); }
        catch (ValidationException ex) { throw new ToolArgumentException(string.Join(" ", ex.Errors.SelectMany(e => e.Value.Select(m => $"{e.Key}: {m}")))); }
        await using var c = await _db.OpenAsync(ct);
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM mkt.MessageTemplates WHERE Code=@Code AND Channel=@Channel AND Language=@Language", input, cancellationToken: ct)) > 0)
            throw new ToolArgumentException($"A {input.Channel} template {input.Code} ({input.Language}) already exists; choose another code.");
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.TemplateDraft, "MESSAGE_TEMPLATE", 0, input.Code, $"Mẫu {input.Channel} nháp: {input.Name}",
            a.RequiredString("reason", 1000), new TemplateDraftPayload(input.Code!, input.Channel!, input.Purpose!, input.Language!, input.Name!, input.Subject,
                input.Body!, input.ProductLine)), ctx, ct);
    }
}
