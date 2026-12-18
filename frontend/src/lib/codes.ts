/**
 * Enumerations mirrored from backend Codes.cs and the SQL CHECK constraints.
 * Labels live in i18n under `enums.<name>.<CODE>`.
 */
export const ProductLines = ['XFLOW', 'HRONLINE', 'CONBASE', 'LANDCORE', 'CUSTOM', 'SERVICE'] as const;
export const LeadStatuses = ['NEW', 'CONTACTED', 'NURTURING', 'QUALIFIED', 'UNQUALIFIED', 'CONVERTED', 'DUPLICATE'] as const;
export const LeadGrades = ['HOT', 'WARM', 'COLD'] as const;
export const Priorities = ['HIGH', 'MEDIUM', 'LOW'] as const;
export const RequestTypes = ['LEAD', 'DEMO', 'CONTACT', 'PRICING', 'TRIAL', 'SUPPORT', 'MANUAL', 'DISCOVERY', 'IMPORT'] as const;
export const SourceChannels = ['WEBSITE', 'DISCOVERY', 'MANUAL', 'IMPORT', 'REFERRAL', 'EVENT', 'OTHER'] as const;
/** Ordered pipeline with default probability (OpportunityStages.Pipeline). */
export const OpportunityPipeline = [
  ['NEW', 5], ['CONTACTED', 10], ['DISCOVERY', 15], ['NEEDS_IDENTIFIED', 25], ['CONSULTED', 35], ['DEMO', 45],
  ['QUOTING', 55], ['QUOTE_SENT', 60], ['NEGOTIATION', 70], ['AWAITING_SIGNATURE', 85], ['WON', 100], ['LOST', 0],
] as const;
export const OpportunityStages = OpportunityPipeline.map(([s]) => s);
export type OpportunityStage = (typeof OpportunityPipeline)[number][0];
export const CustomerStatuses = ['PROSPECT', 'ACTIVE', 'INACTIVE', 'CHURNED'] as const;
export const CompanySizes = ['1-10', '11-50', '51-200', '201-500', '501-1000', '1000+'] as const;
export const ContactRoles = ['REPRESENTATIVE', 'DECISION_MAKER', 'IT', 'BUSINESS', 'FINANCE', 'OTHER'] as const;
export const ActivityTypes = ['CALL', 'EMAIL', 'MEETING', 'DEMO', 'CONSULT', 'DOCUMENT', 'QUOTE', 'FOLLOWUP', 'NOTE', 'SMS', 'ZALO', 'APPOINTMENT', 'SYSTEM'] as const;
export const ActivityEntityTypes = ['LEAD', 'CUSTOMER', 'CONTACT', 'OPPORTUNITY', 'QUOTATION', 'CONTRACT'] as const;
export const TaskStatuses = ['OPEN', 'IN_PROGRESS', 'DONE', 'CANCELLED'] as const;
export const ProductCategories = ['SOFTWARE', 'SERVICE'] as const;
export const LicenseModels = ['PERPETUAL', 'SUBSCRIPTION', 'SERVICE'] as const;
export const ItemTypes = ['LICENSE', 'IMPLEMENTATION', 'CUSTOMIZATION', 'INTEGRATION', 'TRAINING', 'MAINTENANCE', 'UPGRADE', 'HOSTING', 'OTHER'] as const;
export const QuotationTypes = ['NEW', 'RENEWAL', 'UPGRADE', 'CHANGE_REQUEST'] as const;
export const QuotationStatuses = ['DRAFT', 'PENDING_APPROVAL', 'APPROVED', 'REJECTED', 'SENT', 'ACCEPTED', 'DECLINED', 'EXPIRED', 'SUPERSEDED'] as const;
export const ContractTypes = ['NEW', 'RENEWAL', 'APPENDIX', 'UPGRADE'] as const;
export const ContractStatuses = ['DRAFT', 'PENDING_APPROVAL', 'PENDING_SIGNATURE', 'SIGNED', 'IN_PROGRESS', 'COMPLETED', 'LIQUIDATED', 'CANCELLED'] as const;
export const PaymentScheduleStatuses = ['PENDING', 'PARTIAL', 'PAID', 'CANCELLED'] as const;
export const PaymentMethods = ['BANK_TRANSFER', 'CASH', 'CARD', 'GATEWAY', 'OTHER'] as const;
export const PaymentSources = ['MANUAL', 'BANK_WEBHOOK', 'GATEWAY'] as const;
export const PaymentStatuses = ['PENDING_CONFIRMATION', 'CONFIRMED', 'REJECTED', 'REFUNDED'] as const;
export const RefundMethods = ['BANK_TRANSFER', 'CASH', 'OFFSET'] as const;
export const RefundStatuses = ['PENDING_APPROVAL', 'CONFIRMED', 'REJECTED', 'CANCELLED'] as const;
export const IntegrationRequestStatuses = ['ACCEPTED', 'PROCESSED', 'REJECTED', 'FAILED'] as const;
export const WebhookEventStatuses = ['RECEIVED', 'PROCESSED', 'IGNORED', 'FAILED'] as const;
export const SyncLogStatuses = ['PENDING', 'SENT', 'FAILED', 'SKIPPED', 'DEAD'] as const;
export const WorkflowStatuses = ['DRAFT', 'ACTIVE', 'PAUSED', 'ARCHIVED'] as const;
export const ExecutionStatuses = ['RUNNING', 'WAITING', 'COMPLETED', 'FAILED', 'CANCELLED'] as const;
export const MessageChannels = ['EMAIL', 'ZALO', 'SMS'] as const;
export const MessagePurposes = ['TRANSACTIONAL', 'MARKETING'] as const;
export const MessageStatuses = ['QUEUED', 'SENT', 'DELIVERED', 'OPENED', 'CLICKED', 'BOUNCED', 'FAILED', 'BLOCKED'] as const;
export const DataScopes = ['ALL', 'DEPARTMENT', 'OWN', 'CUSTOMER'] as const;
export const FileScanStatuses = ['PENDING', 'CLEAN', 'INFECTED', 'SKIPPED', 'ERROR'] as const;
export const SkillLevels = [1, 2, 3, 4, 5] as const;
export const Languages = ['vi', 'en'] as const;
export const NodeTypes = ['condition', 'delay', 'send_email', 'send_zalo', 'send_sms', 'create_task', 'assign_owner', 'notify', 'update_field', 'webhook', 'ai_generate', 'end'] as const;
export const ReportNames = ['sales-by-owner', 'sales-by-product', 'revenue-by-month', 'leads-by-source', 'receivables', 'pipeline'] as const;

export function stageProbability(stage: string): number {
  return OpportunityPipeline.find(([s]) => s === stage)?.[1] ?? 0;
}

// ---- Delivery (0800_Projects.sql / 0850_Support.sql CHECK constraints)
export const ProjectStatuses = ['PENDING', 'KICKOFF', 'SURVEY', 'BUSINESS_ANALYSIS', 'SOLUTION_DESIGN', 'CONFIGURATION', 'CUSTOM_DEVELOPMENT', 'INTEGRATION',
  'DATA_MIGRATION', 'TESTING', 'TRAINING', 'UAT', 'ACCEPTANCE', 'GO_LIVE', 'WARRANTY', 'COMPLETED', 'ON_HOLD', 'CANCELLED'] as const;
export const HealthStatuses = ['GREEN', 'AMBER', 'RED'] as const;
export const ProjectRoles = ['PM', 'CONSULTANT', 'DEVELOPER', 'TESTER', 'TRAINER', 'DBA', 'INTEGRATION', 'DEVOPS', 'CUSTOMER', 'OBSERVER'] as const;
export const ProjectTaskStatuses = ['TODO', 'IN_PROGRESS', 'WAITING_CUSTOMER', 'IN_REVIEW', 'DONE', 'CANCELLED'] as const;
export const ProjectTaskPriorities = ['HIGH', 'MEDIUM', 'LOW'] as const;
export const DependencyTypes = ['FS', 'SS', 'FF', 'SF'] as const;
export const ApprovalTypes = ['SURVEY', 'BUSINESS_DOCUMENT', 'CONFIGURATION', 'TEST_RESULT', 'TRAINING', 'UAT', 'ACCEPTANCE', 'HANDOVER', 'OTHER'] as const;
export const ApprovalStatuses = ['PENDING', 'APPROVED', 'REJECTED', 'CANCELLED'] as const;
export const DataCategories = ['EMPLOYEES', 'DEPARTMENTS', 'MATERIALS', 'PROJECTS', 'PRODUCTS', 'CUSTOMERS', 'FORMS', 'OTHER'] as const;
export const DataSubmissionStatuses = ['SUBMITTED', 'IN_REVIEW', 'NEEDS_INFO', 'VALID', 'PROCESSED', 'REJECTED'] as const;
export const DataReviewStatuses = ['IN_REVIEW', 'NEEDS_INFO', 'VALID', 'PROCESSED', 'REJECTED'] as const;
export const TicketTypes = ['BUG', 'BUSINESS_ERROR', 'SUPPORT', 'HOWTO', 'CHANGE_REQUEST', 'FEATURE_REQUEST', 'INTEGRATION', 'UPGRADE', 'MAINTENANCE'] as const;
export const TicketPriorities = ['CRITICAL', 'HIGH', 'MEDIUM', 'LOW'] as const;
export const TicketStatuses = ['NEW', 'ACKNOWLEDGED', 'ANALYZING', 'WAITING_CUSTOMER', 'IN_PROGRESS', 'WAITING_TEST', 'RESOLVED', 'WAITING_CONFIRMATION', 'CLOSED'] as const;
export const TicketChannels = ['PORTAL', 'STAFF', 'EMAIL', 'PHONE', 'WEBSITE'] as const;
export const ScopeDecisions = ['UNDECIDED', 'IN_SCOPE', 'BILLABLE', 'OUT_OF_SCOPE'] as const;
export const ChangeRequestStatuses = ['DRAFT', 'ESTIMATED', 'QUOTED', 'APPROVED', 'REJECTED', 'IN_PROGRESS', 'DONE', 'CANCELLED'] as const;
export const KbStatuses = ['DRAFT', 'PUBLISHED', 'ARCHIVED'] as const;

/** Allowed ticket transitions, mirrored from backend Core/Support/SlaCalculator.cs (TicketStatuses.Allowed). */
export const TicketTransitions: Record<string, readonly string[]> = {
  NEW: ['ACKNOWLEDGED', 'ANALYZING', 'IN_PROGRESS', 'WAITING_CUSTOMER', 'CLOSED'],
  ACKNOWLEDGED: ['ANALYZING', 'IN_PROGRESS', 'WAITING_CUSTOMER', 'RESOLVED', 'CLOSED'],
  ANALYZING: ['WAITING_CUSTOMER', 'IN_PROGRESS', 'RESOLVED', 'CLOSED'],
  WAITING_CUSTOMER: ['ANALYZING', 'IN_PROGRESS', 'RESOLVED', 'CLOSED'],
  IN_PROGRESS: ['WAITING_CUSTOMER', 'WAITING_TEST', 'RESOLVED'],
  WAITING_TEST: ['IN_PROGRESS', 'RESOLVED'],
  RESOLVED: ['WAITING_CONFIRMATION', 'CLOSED', 'IN_PROGRESS'],
  WAITING_CONFIRMATION: ['CLOSED', 'IN_PROGRESS'],
  CLOSED: ['IN_PROGRESS'],
};
export function nextTicketStatuses(status: string): readonly string[] {
  return TicketTransitions[status] ?? [];
}

// ---- Marketing (0600_Marketing_Campaigns.sql, Core/Marketing/MarketingCodes.cs)
export const CampaignStatuses = ['DRAFT', 'SCHEDULED', 'SENDING', 'PAUSED', 'COMPLETED', 'CANCELLED'] as const;
/** Marketing campaigns may only use these channels (ZALO is refused by the backend). */
export const CampaignChannels = ['EMAIL', 'SMS'] as const;
export const RecipientStatuses = ['QUEUED', 'SENT', 'SKIPPED', 'FAILED'] as const;
