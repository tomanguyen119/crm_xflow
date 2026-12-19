namespace XFlow.Crm.Core.Domain;

public static class ProductLines
{
    public const string XFlow = "XFLOW", HrOnline = "HRONLINE", ConBase = "CONBASE", LandCore = "LANDCORE", Custom = "CUSTOM", Service = "SERVICE";
    public static readonly string[] All = { XFlow, HrOnline, ConBase, LandCore, Custom, Service };

    public static string DisplayName(string? line) => line switch
    {
        XFlow => "xFlow AI", HrOnline => "HrOnline", ConBase => "ConBase", LandCore => "LandCore",
        Custom => "Giải pháp tùy chỉnh", Service => "Dịch vụ", _ => "xFlow AI"
    };
}

public static class LeadStatuses
{
    public const string New = "NEW", Contacted = "CONTACTED", Nurturing = "NURTURING", Qualified = "QUALIFIED",
        Unqualified = "UNQUALIFIED", Converted = "CONVERTED", Duplicate = "DUPLICATE";
    public static readonly string[] All = { New, Contacted, Nurturing, Qualified, Unqualified, Converted, Duplicate };
}

public static class RequestTypes
{
    public const string Lead = "LEAD", Demo = "DEMO", Contact = "CONTACT", Pricing = "PRICING", Trial = "TRIAL",
        Support = "SUPPORT", Manual = "MANUAL", Discovery = "DISCOVERY", Import = "IMPORT";

    public static string Label(string type, string lang = "vi") => (type, lang) switch
    {
        (Demo, "en") => "demo", (Contact, "en") => "contact", (Pricing, "en") => "pricing", (Trial, "en") => "trial", (Support, "en") => "support", (_, "en") => "consultation",
        (Demo, _) => "đăng ký demo", (Contact, _) => "liên hệ", (Pricing, _) => "báo giá", (Trial, _) => "dùng thử", (Support, _) => "hỗ trợ", _ => "tư vấn"
    };
}

public static class OpportunityStages
{
    public const string New = "NEW", Contacted = "CONTACTED", Discovery = "DISCOVERY", NeedsIdentified = "NEEDS_IDENTIFIED",
        Consulted = "CONSULTED", Demo = "DEMO", Quoting = "QUOTING", QuoteSent = "QUOTE_SENT", Negotiation = "NEGOTIATION",
        AwaitingSignature = "AWAITING_SIGNATURE", Won = "WON", Lost = "LOST";

    /// <summary>Ordered pipeline with the default win probability of each stage.</summary>
    public static readonly (string Code, int Probability)[] Pipeline =
    {
        (New, 5), (Contacted, 10), (Discovery, 15), (NeedsIdentified, 25), (Consulted, 35), (Demo, 45),
        (Quoting, 55), (QuoteSent, 60), (Negotiation, 70), (AwaitingSignature, 85), (Won, 100), (Lost, 0)
    };

    public static bool IsValid(string stage) => Pipeline.Any(p => p.Code == stage);
    public static bool IsClosed(string stage) => stage is Won or Lost;
    public static int DefaultProbability(string stage) => Pipeline.First(p => p.Code == stage).Probability;
}

public static class EventTypes
{
    public const string LeadCreated = "lead.created", LeadStatusChanged = "lead.status_changed", LeadAssigned = "lead.assigned",
        LeadConverted = "lead.converted", CustomerCreated = "customer.created",
        OpportunityCreated = "opportunity.created", OpportunityStageChanged = "opportunity.stage_changed", OpportunityWon = "opportunity.won",
        OpportunityLost = "opportunity.lost", OpportunityStale = "opportunity.stale",
        QuotationSubmitted = "quotation.submitted", QuotationApproved = "quotation.approved", QuotationRejected = "quotation.rejected",
        QuotationSent = "quotation.sent", QuotationExpired = "quotation.expired",
        ContractCreated = "contract.created", ContractSigned = "contract.signed", ContractStatusChanged = "contract.status_changed",
        PaymentRecorded = "payment.recorded", PaymentConfirmed = "payment.confirmed", PaymentOverdue = "payment.overdue",
        ContractDeploymentReady = "contract.deployment_ready",
        MaintenanceExpiring = "contract.maintenance_expiring", WarrantyExpiring = "contract.warranty_expiring",
        TaskOverdue = "task.overdue", WebsiteEventReceived = "website.event_received",
        CampaignSent = "campaign.sent", CampaignLinkClicked = "campaign.link_clicked";

    public static readonly string[] Triggerable =
    {
        LeadCreated, LeadStatusChanged, LeadAssigned, LeadConverted, CustomerCreated, OpportunityCreated, OpportunityStageChanged,
        OpportunityWon, OpportunityLost, OpportunityStale, QuotationSubmitted, QuotationApproved, QuotationRejected, QuotationSent,
        QuotationExpired, ContractCreated, ContractSigned, ContractStatusChanged, PaymentRecorded, PaymentConfirmed, PaymentOverdue,
        ContractDeploymentReady, MaintenanceExpiring, WarrantyExpiring, TaskOverdue, WebsiteEventReceived,
        "quotation.accepted", "quotation.declined", "quotation.version_created", "payment.rejected", "payment.bank_unmatched",
        "payment.refund_requested", "payment.refunded", "payment.refund_rejected", "contract.deployment_condition_lost", "contract.deployment_condition_restored",
        "quotation.viewed", "contract.appendix_approved", "contract.esign_failed", "contract.payment_proof_submitted", "contract.accepted",
        "project.created", "project.status_changed", "project.approval_requested", "project.approval_responded", "project.accepted",
        "project.customer_commented", "project.data_submitted", "project.meeting_scheduled", "project.meeting_completed", "project.task_overdue",
        "ticket.created", "ticket.status_changed", "ticket.assigned", "ticket.sla_warning", "ticket.sla_breached",
        "ticket.sla_escalated", "ticket.agreed_due_overdue",
        "ticket.customer_replied", "ticket.closed", "change_request.created", "change_request.status_changed", "change_request.billing_changed",
        "customer.health_changed",
        CampaignSent, CampaignLinkClicked,
        "renewal.succeeded", "renewal.expired", "contract.service_expiring",
        Messaging.ZaloSmsCodes.MessageReplied,
        Messaging.ZaloSmsCodes.AppointmentReminderDue, Messaging.ZaloSmsCodes.PaymentReminderDue
    };
}

public static class Permissions
{
    public const string DashboardView = "dashboard.view";
    public const string LeadsView = "leads.view", LeadsCreate = "leads.create", LeadsUpdate = "leads.update", LeadsDelete = "leads.delete",
        LeadsAssign = "leads.assign", LeadsImport = "leads.import", LeadsConvert = "leads.convert";
    public const string CustomersView = "customers.view", CustomersCreate = "customers.create", CustomersUpdate = "customers.update", CustomersDelete = "customers.delete";
    public const string OpportunitiesView = "opportunities.view", OpportunitiesCreate = "opportunities.create", OpportunitiesUpdate = "opportunities.update", OpportunitiesDelete = "opportunities.delete",
        OpportunitiesReopen = "opportunities.reopen";
    public const string ActivitiesManage = "activities.manage", TasksView = "tasks.view", TasksManage = "tasks.manage";
    public const string ProductsView = "products.view", ProductsManage = "products.manage";
    public const string QuotationsView = "quotations.view", QuotationsCreate = "quotations.create", QuotationsUpdate = "quotations.update",
        QuotationsApprove = "quotations.approve", QuotationsSend = "quotations.send";
    public const string ContractsView = "contracts.view", ContractsCreate = "contracts.create", ContractsUpdate = "contracts.update",
        ContractsApprove = "contracts.approve", ContractsSign = "contracts.sign", ContractsAcceptance = "contracts.acceptance";
    public const string SkillsView = "skills.view", SkillsManage = "skills.manage";
    public const string PaymentsView = "payments.view", PaymentsRecord = "payments.record", PaymentsConfirm = "payments.confirm", ReceivablesView = "receivables.view";
    public const string IntegrationManage = "integration.manage";
    public const string AutomationView = "automation.view", AutomationManage = "automation.manage", AutomationApprove = "automation.approve";
    public const string MessagingManage = "messaging.manage";
    public const string UsersView = "users.view", UsersManage = "users.manage", RolesManage = "roles.manage", AuditView = "audit.view", SettingsManage = "settings.manage";
}
