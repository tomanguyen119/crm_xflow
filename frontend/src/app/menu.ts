import type { LucideIcon } from 'lucide-react';
import {
  AtSign, BarChart3, Bell, CalendarDays, Boxes, Briefcase, Building2, CalendarRange, CheckSquare, ClipboardList, Contact, FileSignature, FileText, FolderKanban, Gauge,
  GitBranch, History, KeyRound, LayoutDashboard, LifeBuoy, ListChecks, Mail, MailX, Megaphone, Network, Radar, Receipt, ScrollText, Search, Send,
  Settings2, ShieldCheck, CalendarClock, SlidersHorizontal, Archive, Tags, Target, TrendingUp, UserCog, Users, Wallet, Webhook, Workflow, Globe, RefreshCcw, Database, Award, BookOpen, Filter, Tag, Bot, Inbox, Lightbulb, HeartPulse, Repeat, Shuffle, MessageCircle, Smartphone,
  Bug, ChartLine, ChartPie, CreditCard, FileClock, FilePlus, Kanban, MessagesSquare, MonitorSmartphone, Presentation, Puzzle, SearchCheck, Zap, Grid3x3,
} from 'lucide-react';
import type { PermissionRequirement } from '@/lib/permissions';
import { LeadNurturePerms, P } from '@/lib/permissions';

export interface MenuItem {
  key: string;
  /** i18n key under nav.* */
  label: string;
  /** Route, optionally with a query string that opens a filtered list or a tab (e.g. `/tickets?status=CLOSED`). */
  to: string;
  icon: LucideIcon;
  perm?: PermissionRequirement;
}

export interface MenuGroup { key: string; label: string; items: MenuItem[] }

export const DISCOVERY_VIEW: PermissionRequirement = P.DiscoveryView;
export const DISCOVERY_MANAGE: PermissionRequirement = P.DiscoveryManage;

const REPORTS_ANY: PermissionRequirement = { anyOf: [P.DashboardView, P.ReceivablesView, P.ProjectsView, P.TicketsView, P.ContractsView] };

/** The menu in the order of the specification (PHẦN XIV, 10 groups). Entries that open a filtered view carry the filter in the query string. */
export const menu: MenuGroup[] = [
  {
    key: 'overview', label: 'overview', items: [
      { key: 'exec', label: 'executiveDashboard', to: '/', icon: LayoutDashboard, perm: P.DashboardView },
      { key: 'aiInsights', label: 'aiManagementCenter', to: '/ai/insights', icon: Lightbulb, perm: P.AiUse },
      { key: 'notifications', label: 'notifications', to: '/notifications', icon: Bell },
      { key: 'tasks', label: 'myTasks', to: '/tasks', icon: CheckSquare, perm: P.TasksView },
    ],
  },
  {
    key: 'discovery', label: 'discovery', items: [
      { key: 'campaigns', label: 'discoveryCampaigns', to: '/discovery/campaigns', icon: Radar, perm: DISCOVERY_VIEW },
      { key: 'sources', label: 'discoverySources', to: '/discovery/sources', icon: Database, perm: P.DiscoveryManage },
      { key: 'results', label: 'discoveredCompanies', to: '/discovery/results?status=all', icon: ListChecks, perm: DISCOVERY_VIEW },
      { key: 'pendingLeads', label: 'leadsPendingVerification', to: '/discovery/results?status=NEW', icon: SearchCheck, perm: DISCOVERY_VIEW },
      { key: 'leadScoring', label: 'leadScoring', to: '/settings/lead-scoring', icon: SlidersHorizontal, perm: P.SettingsManage },
      { key: 'leadAssignment', label: 'leadAssignment', to: '/settings/lead-assignment', icon: Shuffle, perm: LeadNurturePerms.LeadRulesManage },
    ],
  },
  {
    key: 'marketing', label: 'marketing', items: [
      { key: 'mktDash', label: 'marketingDashboard', to: '/dashboard/marketing', icon: Gauge, perm: P.DashboardView },
      { key: 'mktCampaigns', label: 'campaigns', to: '/marketing/campaigns', icon: Megaphone, perm: P.CampaignsView },
      { key: 'emailPlatform', label: 'emailPlatform', to: '/email', icon: AtSign, perm: P.MessagingManage },
      { key: 'zaloOa', label: 'zaloOa', to: '/messaging/zalo', icon: MessageCircle, perm: P.MessagingManage },
      { key: 'smsSpend', label: 'smsSpend', to: '/messaging/sms', icon: Smartphone, perm: P.MessagingManage },
      { key: 'templates', label: 'messageTemplates', to: '/messaging/templates', icon: Mail, perm: P.MessagingManage },
      { key: 'nurture', label: 'nurtureSequences', to: '/marketing/nurture', icon: Repeat, perm: LeadNurturePerms.NurtureView },
      { key: 'segments', label: 'segments', to: '/marketing/segments', icon: Filter, perm: P.SegmentsManage },
      { key: 'mktTags', label: 'tags', to: '/marketing/tags', icon: Tag, perm: P.SegmentsManage },
      { key: 'unsub', label: 'unsubscribes', to: '/messaging/unsubscribes', icon: MailX, perm: P.MessagingManage },
      { key: 'msgLogs', label: 'messageLogs', to: '/messaging/logs', icon: Send, perm: P.MessagingManage },
    ],
  },
  {
    key: 'sales', label: 'sales', items: [
      { key: 'leads', label: 'leads', to: '/leads', icon: Target, perm: P.LeadsView },
      { key: 'customers', label: 'customers', to: '/customers', icon: Building2, perm: P.CustomersView },
      { key: 'contacts', label: 'contacts', to: '/contacts', icon: Contact, perm: P.CustomersView },
      { key: 'opps', label: 'opportunities', to: '/opportunities?view=list', icon: Briefcase, perm: P.OpportunitiesView },
      { key: 'activities', label: 'activities', to: '/activities', icon: CalendarClock, perm: { anyOf: [P.ActivitiesManage, P.TasksView] } },
      { key: 'consultations', label: 'consultations', to: '/activities?type=CONSULT', icon: MessagesSquare, perm: { anyOf: [P.ActivitiesManage, P.TasksView] } },
      { key: 'demos', label: 'demos', to: '/activities?type=DEMO', icon: Presentation, perm: { anyOf: [P.ActivitiesManage, P.TasksView] } },
      { key: 'pipeline', label: 'pipeline', to: '/opportunities?view=kanban', icon: Kanban, perm: P.OpportunitiesView },
      { key: 'salesDash', label: 'salesDashboard', to: '/dashboard/sales', icon: TrendingUp, perm: P.DashboardView },
    ],
  },
  {
    key: 'productsSales', label: 'productsSales', items: [
      { key: 'products', label: 'products', to: '/products', icon: Boxes, perm: P.ProductsView },
      { key: 'modules', label: 'modules', to: '/products/modules', icon: Puzzle, perm: P.ProductsView },
      { key: 'priceLists', label: 'priceLists', to: '/price-lists', icon: Tags, perm: P.ProductsView },
      { key: 'quotations', label: 'quotations', to: '/quotations', icon: FileText, perm: P.QuotationsView },
      { key: 'contracts', label: 'contracts', to: '/contracts', icon: FileSignature, perm: P.ContractsView },
      { key: 'appendices', label: 'contractAppendices', to: '/contracts/appendices', icon: FilePlus, perm: P.ContractsView },
      { key: 'payments', label: 'payments', to: '/payments', icon: Wallet, perm: P.PaymentsView },
      { key: 'receivables', label: 'receivables', to: '/receivables', icon: Receipt, perm: P.ReceivablesView },
      { key: 'renewals', label: 'renewals', to: '/renewals', icon: RefreshCcw, perm: P.RenewalsView },
    ],
  },
  {
    key: 'projects', label: 'projects', items: [
      { key: 'projects', label: 'projectsList', to: '/projects', icon: FolderKanban, perm: P.ProjectsView },
      { key: 'projectDash', label: 'projectDashboard', to: '/dashboard/projects', icon: Gauge, perm: P.ProjectsView },
      { key: 'checklistTemplates', label: 'checklistTemplates', to: '/projects/checklist-templates', icon: ListChecks, perm: P.ProjectsTemplatesManage },
      { key: 'skills', label: 'skills', to: '/system/skills', icon: Award, perm: P.UsersView },
    ],
  },
  {
    key: 'support', label: 'support', items: [
      { key: 'portalUsers', label: 'customerPortal', to: '/system/users?userType=CUSTOMER', icon: MonitorSmartphone, perm: P.UsersView },
      { key: 'tickets', label: 'tickets', to: '/tickets', icon: LifeBuoy, perm: P.TicketsView },
      { key: 'bugs', label: 'bugs', to: '/bugs', icon: Bug, perm: P.BugsView },
      { key: 'changeRequests', label: 'changeRequests', to: '/change-requests', icon: CalendarRange, perm: P.TicketsView },
      { key: 'sla', label: 'slaPolicies', to: '/sla-policies', icon: Globe, perm: P.TicketsView },
      { key: 'kb', label: 'knowledgeBase', to: '/kb', icon: BookOpen, perm: P.TicketsView },
      { key: 'customerSuccess', label: 'customerSuccess', to: '/customer-success', icon: HeartPulse, perm: P.CustomerSuccessView },
      { key: 'supportHistory', label: 'supportHistory', to: '/tickets?status=CLOSED', icon: FileClock, perm: P.TicketsView },
      { key: 'supportDash', label: 'supportDashboard', to: '/dashboard/support', icon: ChartLine, perm: P.TicketsView },
    ],
  },
  {
    key: 'automation', label: 'automation', items: [
      { key: 'workflows', label: 'workflows', to: '/automation/workflows', icon: Workflow, perm: P.AutomationView },
      { key: 'aiChat', label: 'aiChat', to: '/ai', icon: Bot, perm: P.AiUse },
      { key: 'aiActions', label: 'aiActions', to: '/ai/actions', icon: Inbox, perm: P.AiUse },
      { key: 'aiSettings', label: 'aiSettings', to: '/ai/settings', icon: Settings2, perm: [P.AiUse, P.AiSettingsManage] },
      { key: 'executions', label: 'executions', to: '/automation/executions', icon: History, perm: P.AutomationView },
      { key: 'webhookMgmt', label: 'webhookManagement', to: '/integration/webhooks', icon: Webhook, perm: P.IntegrationManage },
    ],
  },
  {
    key: 'reports', label: 'reports', items: [
      { key: 'reports', label: 'reports', to: '/reports', icon: BarChart3, perm: REPORTS_ANY },
      { key: 'salesReport', label: 'salesReport', to: '/reports?tab=tables&report=sales-by-owner', icon: TrendingUp, perm: P.DashboardView },
      { key: 'marketingReport', label: 'marketingReport', to: '/reports?tab=marketing', icon: ChartPie, perm: P.DashboardView },
      { key: 'revenueReport', label: 'revenueReport', to: '/reports?tab=tables&report=revenue-by-month', icon: ChartLine, perm: P.DashboardView },
      { key: 'receivablesReport', label: 'receivablesReport', to: '/reports?tab=tables&report=receivables', icon: Receipt, perm: P.ReceivablesView },
      { key: 'projectReport', label: 'projectReport', to: '/reports?tab=projects', icon: FolderKanban, perm: P.ProjectsView },
      { key: 'ticketReport', label: 'ticketReport', to: '/reports?tab=tickets', icon: LifeBuoy, perm: P.TicketsView },
      { key: 'renewalReport', label: 'renewalReport', to: '/reports?tab=renewals', icon: RefreshCcw, perm: P.ContractsView },
    ],
  },
  {
    key: 'system', label: 'system', items: [
      { key: 'users', label: 'users', to: '/system/users', icon: Users, perm: P.UsersView },
      { key: 'departments', label: 'departments', to: '/system/departments', icon: Network, perm: P.UsersView },
      { key: 'roles', label: 'roles', to: '/system/roles', icon: ShieldCheck, perm: P.RolesManage },
      { key: 'skillMatrix', label: 'skillMatrix', to: '/system/skill-matrix', icon: Grid3x3, perm: P.SkillsView },
      { key: 'apps', label: 'integrationApps', to: '/integration/applications', icon: KeyRound, perm: P.IntegrationManage },
      { key: 'apiDocs', label: 'integrationDocs', to: '/integration/docs', icon: BookOpen, perm: P.IntegrationManage },
      { key: 'requests', label: 'integrationRequests', to: '/integration/requests', icon: ClipboardList, perm: P.IntegrationManage },
      { key: 'sync', label: 'syncLogs', to: '/integration/sync-logs', icon: GitBranch, perm: P.IntegrationManage },
      { key: 'webhooks', label: 'webhookEvents', to: '/integration/webhook-events', icon: Webhook, perm: P.IntegrationManage },
      { key: 'providers', label: 'providers', to: '/messaging/providers', icon: Bell, perm: P.MessagingManage },
      { key: 'paymentSettings', label: 'paymentSettings', to: '/system/payment-settings', icon: CreditCard, perm: P.SettingsManage },
      { key: 'automationSettings', label: 'automationSettings', to: '/automation/settings', icon: Zap, perm: P.AutomationView },
      { key: 'holidays', label: 'holidays', to: '/system/holidays', icon: CalendarDays, perm: P.SettingsManage },
      { key: 'workspaceSettings', label: 'workspaceSettings', to: '/system/workspace', icon: Archive, perm: P.SettingsManage },
      { key: 'audit', label: 'auditLogs', to: '/system/audit-logs', icon: ScrollText, perm: P.AuditView },
    ],
  },
];

/** Menu groups the user can see: items filtered by permission; a group without any permitted item is hidden (no empty headers). */
export function visibleMenuGroups(groups: MenuGroup[], can: (perm: MenuItem['perm']) => boolean): MenuGroup[] {
  return groups
    .map((g) => ({ ...g, items: g.items.filter((i) => can(i.perm)) }))
    .filter((g) => g.items.length > 0);
}

function splitTo(to: string): { path: string; params: [string, string][] } {
  const [path, query = ''] = to.split('?');
  return { path, params: [...new URLSearchParams(query).entries()] };
}

const pathMatches = (path: string, pathname: string) => (path === '/' ? pathname === '/' : pathname === path || pathname.startsWith(`${path}/`));

/**
 * The menu entry of the current location as `group:item`. The longest matching path wins; among entries with the same path,
 * the one whose query parameters are all present in the URL (the most parameters first), otherwise the one with the fewest
 * parameters (e.g. a detail page under `/tickets/…` highlights "Tickets", not "Bug management").
 */
export function activeMenuKey(groups: MenuGroup[], pathname: string, search: string): string | null {
  const current = new URLSearchParams(search);
  let best: { key: string; score: number } | null = null;
  for (const g of groups)
    for (const item of g.items) {
      const { path, params } = splitTo(item.to);
      if (!pathMatches(path, pathname)) continue;
      const full = params.length > 0 && params.every(([k, v]) => current.get(k) === v);
      const score = path.length * 1000 + (full ? 500 + params.length : 100 - params.length);
      if (!best || score > best.score) best = { key: `${g.key}:${item.key}`, score };
    }
  return best?.key ?? null;
}

// re-exported to keep icon imports tree-shaken in one place
export const icons = { Search, Settings2, UserCog, Megaphone };
