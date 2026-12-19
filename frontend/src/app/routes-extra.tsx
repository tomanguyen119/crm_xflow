import { lazy, type ComponentType } from 'react';
import { LeadNurturePerms, P } from '@/lib/permissions';
import type { AppRoute } from './App';
import { DISCOVERY_VIEW } from './menu';
import { keyedBySearch } from './keyedBySearch';

type Mod = Record<string, ComponentType>;
/** Lazy-load a named export from a page module. */
const named = (f: () => Promise<Mod>, name: string) => lazy(() => f().then((m) => ({ default: m[name] })));
const page = (f: () => Promise<{ default: ComponentType }>) => lazy(f);

const integrationLogs = () => import('@/pages/integration/LogPages') as unknown as Promise<Mod>;
const messaging = () => import('@/pages/automation/MessagingPages') as unknown as Promise<Mod>;
const discovery = () => import('@/pages/discovery/DiscoveryPages') as unknown as Promise<Mod>;
const executions = () => import('@/pages/automation/ExecutionsPage') as unknown as Promise<Mod>;
const campaigns = () => import('@/pages/marketing/CampaignPages') as unknown as Promise<Mod>;
const segments = () => import('@/pages/marketing/SegmentPages') as unknown as Promise<Mod>;
const aiPages = () => import('@/pages/ai/AiPages') as unknown as Promise<Mod>;
const aiChat = () => import('@/pages/ai/AiChatPage') as unknown as Promise<Mod>;
/** One component for both chat routes, so the turn being streamed survives the switch from /ai to /ai/c/:id after the conversation is created. */
const AiChat = named(aiChat, 'AiChatPage');
const support = () => import('@/pages/support/SupportPages') as unknown as Promise<Mod>;
const bugs = () => import('@/pages/support/bugs/BugPages') as unknown as Promise<Mod>;
const nurture = () => import('@/pages/nurture/NurturePages') as unknown as Promise<Mod>;
const zaloSms = () => import('@/pages/messaging/ZaloSmsPages') as unknown as Promise<Mod>;
const menuPages = () => import('@/pages/menu/MenuPages') as unknown as Promise<Mod>;
const deliveryDash = () => import('@/pages/dashboard/DeliveryDashboardPages') as unknown as Promise<Mod>;

export const appRoutesExtra: AppRoute[] = [
  { path: '/integration/applications', perm: P.IntegrationManage, element: page(() => import('@/pages/integration/ApplicationsPage')) },
  { path: '/integration/applications/:id', perm: P.IntegrationManage, element: page(() => import('@/pages/integration/ApplicationDetailPage')) },
  { path: '/integration/requests', perm: P.IntegrationManage, element: named(integrationLogs, 'RequestsPage') },
  { path: '/integration/sync-logs', perm: P.IntegrationManage, element: named(integrationLogs, 'SyncLogsPage') },
  { path: '/integration/webhook-events', perm: P.IntegrationManage, element: named(integrationLogs, 'WebhookEventsPage') },
  // menu entries without a page of their own before (spec PHẦN XIV)
  { path: '/integration/webhooks', perm: P.IntegrationManage, element: named(menuPages, 'WebhookManagementPage') },
  { path: '/products/modules', perm: P.ProductsView, element: named(menuPages, 'ModulesPage') },
  { path: '/contracts/appendices', perm: P.ContractsView, element: named(menuPages, 'ContractAppendicesPage') },
  { path: '/system/payment-settings', perm: P.SettingsManage, element: named(menuPages, 'PaymentSettingsPage') },
  { path: '/automation/settings', perm: P.AutomationView, element: named(menuPages, 'AutomationSettingsPage') },
  { path: '/integration/docs', perm: P.IntegrationManage, element: page(() => import('@/pages/integration/ApiDocsPage')) },
  { path: '/automation/workflows', perm: P.AutomationView, element: page(() => import('@/pages/automation/WorkflowsPage')) },
  { path: '/automation/workflows/:id', perm: P.AutomationView, element: page(() => import('@/pages/automation/WorkflowBuilderPage')) },
  { path: '/automation/executions', perm: P.AutomationView, element: page(() => import('@/pages/automation/ExecutionsPage')) },
  { path: '/automation/executions/:id', perm: P.AutomationView, element: named(executions, 'ExecutionDetailPage') },
  { path: '/messaging/templates', perm: P.MessagingManage, element: named(messaging, 'TemplatesPage') },
  { path: '/messaging/logs', perm: P.MessagingManage, element: named(messaging, 'MessageLogsPage') },
  { path: '/messaging/providers', perm: P.MessagingManage, element: named(messaging, 'ProvidersPage') },
  { path: '/messaging/unsubscribes', perm: P.MessagingManage, element: named(messaging, 'UnsubscribesPage') },
  { path: '/email', perm: P.MessagingManage, element: page(() => import('@/pages/email/EmailPlatformPage')) },
  { path: '/email/templates/:id', perm: P.MessagingManage, element: page(() => import('@/pages/email/EmailDesignerPage')) },
  { path: '/messaging/zalo', perm: P.MessagingManage, element: named(zaloSms, 'ZaloOaPage') },
  { path: '/messaging/zalo/callback', perm: P.MessagingManage, element: named(zaloSms, 'ZaloCallbackPage') },
  { path: '/messaging/sms', perm: P.MessagingManage, element: named(zaloSms, 'SmsPage') },
  { path: '/discovery/campaigns', perm: DISCOVERY_VIEW, element: named(discovery, 'CampaignsPage') },
  { path: '/discovery/campaigns/:id', perm: DISCOVERY_VIEW, element: named(discovery, 'CampaignDetailPage') },
  { path: '/discovery/results', perm: DISCOVERY_VIEW, element: keyedBySearch(named(discovery, 'ResultsPage')) },
  { path: '/discovery/sources', perm: P.DiscoveryManage, element: named(discovery, 'SourcesPage') },
  { path: '/marketing/campaigns', perm: P.CampaignsView, element: named(campaigns, 'CampaignsPage') },
  { path: '/marketing/campaigns/:id', perm: P.CampaignsView, element: named(campaigns, 'CampaignDetailPage') },
  { path: '/marketing/segments', perm: { anyOf: [P.CampaignsView, P.SegmentsManage] }, element: named(segments, 'SegmentsPage') },
  { path: '/marketing/segments/:id', perm: { anyOf: [P.CampaignsView, P.SegmentsManage] }, element: named(segments, 'SegmentEditorPage') },
  { path: '/marketing/tags', perm: P.SegmentsManage, element: named(() => import('@/pages/marketing/TagsPage') as unknown as Promise<Mod>, 'TagsPage') },
  { path: '/marketing/nurture', perm: LeadNurturePerms.NurtureView, element: named(nurture, 'NurtureSequencesPage') },
  { path: '/marketing/nurture/:id', perm: LeadNurturePerms.NurtureView, element: named(nurture, 'NurtureSequencePage') },
  { path: '/settings/lead-assignment', perm: LeadNurturePerms.LeadRulesManage, element: page(() => import('@/pages/nurture/AssignmentRulesPage')) },
  { path: '/ai', perm: P.AiUse, element: AiChat },
  { path: '/ai/c/:id', perm: P.AiUse, element: AiChat },
  { path: '/ai/actions', perm: P.AiUse, element: named(aiPages, 'AiActionsPage') },
  { path: '/ai/insights', perm: P.AiUse, element: named(aiPages, 'AiInsightsPage') },
  { path: '/ai/settings', perm: [P.AiUse, P.AiSettingsManage], element: named(aiPages, 'AiSettingsPage') },
  { path: '/renewals', perm: P.RenewalsView, element: page(() => import('@/pages/renewals/RenewalsPage')) },
  { path: '/reports', perm: { anyOf: [P.DashboardView, P.ReceivablesView, P.ProjectsView, P.TicketsView, P.ContractsView] }, element: page(() => import('@/pages/reports/ReportsPage')) },
  { path: '/system/users', perm: P.UsersView, element: keyedBySearch(page(() => import('@/pages/system/UsersPage'))) },
  { path: '/system/roles', perm: P.RolesManage, element: page(() => import('@/pages/system/RolesPage')) },
  { path: '/system/departments', perm: P.UsersView, element: page(() => import('@/pages/system/DepartmentsPage')) },
  { path: '/system/holidays', perm: P.SettingsManage, element: page(() => import('@/pages/system/HolidaysPage')) },
  { path: '/system/skills', perm: P.UsersView, element: page(() => import('@/pages/system/SkillsPage')) },
  { path: '/system/skill-matrix', perm: P.SkillsView, element: page(() => import('@/pages/system/SkillMatrixPage')) },
  { path: '/system/audit-logs', perm: P.AuditView, element: page(() => import('@/pages/system/AuditLogsPage')) },
  { path: '/profile', element: page(() => import('@/pages/system/ProfilePage')) },
  // Workspace: calendar, notification center, admin settings
  { path: '/activities', perm: { anyOf: [P.ActivitiesManage, P.TasksView] }, element: page(() => import('@/pages/workspace/ActivitiesPage')) },
  { path: '/notifications', element: page(() => import('@/pages/workspace/NotificationsPage')) },
  { path: '/settings/lead-scoring', perm: P.SettingsManage, element: page(() => import('@/pages/workspace/LeadScoringPage')) },
  { path: '/system/workspace', perm: P.SettingsManage, element: page(() => import('@/pages/workspace/WorkspaceSettingsPage')) },
  // Delivery: projects & support
  { path: '/dashboard/projects', perm: P.ProjectsView, element: named(deliveryDash, 'ProjectDashboardPage') },
  { path: '/dashboard/support', perm: P.TicketsView, element: named(deliveryDash, 'SupportDashboardPage') },
  { path: '/projects', perm: P.ProjectsView, element: page(() => import('@/pages/projects/ProjectsPage')) },
  { path: '/projects/checklist-templates', perm: P.ProjectsTemplatesManage, element: page(() => import('@/pages/projects/ChecklistTemplatesPage')) },
  { path: '/projects/:id', perm: P.ProjectsView, element: page(() => import('@/pages/projects/ProjectDetailPage')) },
  { path: '/tickets', perm: P.TicketsView, element: keyedBySearch(named(support, 'TicketsPage')) },
  { path: '/tickets/:id', perm: P.TicketsView, element: named(support, 'TicketDetailPage') },
  { path: '/bugs', perm: P.BugsView, element: named(bugs, 'BugsPage') },
  { path: '/bugs/:id', perm: P.BugsView, element: named(bugs, 'BugDetailPage') },
  { path: '/change-requests', perm: P.TicketsView, element: named(support, 'ChangeRequestsPage') },
  { path: '/sla-policies', perm: P.TicketsView, element: named(support, 'SlaPoliciesPage') },
  { path: '/kb', perm: P.TicketsView, element: named(support, 'KbListPage') },
  { path: '/kb/:id', perm: P.TicketsView, element: named(support, 'KbArticlePage') },
  { path: '/customer-success', perm: P.CustomerSuccessView, element: named(() => import('@/pages/customerSuccess/CustomerSuccessPage') as unknown as Promise<Mod>, 'CustomerSuccessPage') },
];

const portal = () => import('@/pages/portal/PortalPages') as unknown as Promise<Mod>;

/** Customer portal routes (relative to /portal; '' is the index). */
export const portalRoutes: AppRoute[] = [
  { path: '', perm: P.PortalAccess, element: named(portal, 'PortalDashboardPage') },
  { path: 'projects', perm: P.PortalAccess, element: named(portal, 'PortalProjectsPage') },
  { path: 'projects/:id', perm: P.PortalAccess, element: named(portal, 'PortalProjectDetailPage') },
  { path: 'tickets', perm: P.PortalTickets, element: named(portal, 'PortalTicketsPage') },
  { path: 'tickets/:id', perm: P.PortalTickets, element: named(portal, 'PortalTicketDetailPage') },
  { path: 'kb', perm: P.PortalAccess, element: named(portal, 'PortalKbPage') },
  { path: 'kb/:id', perm: P.PortalAccess, element: named(portal, 'PortalKbArticlePage') },
  { path: 'profile', element: page(() => import('@/pages/system/ProfilePage')) },
];
