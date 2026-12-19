import type { LucideIcon } from 'lucide-react';
import {
  AtSign, BarChart3, Bell, CalendarDays, Boxes, Briefcase, Building2, CalendarRange, CheckSquare, ClipboardList, Contact, FileSignature, FileText, FolderKanban, Gauge,
  GitBranch, History, KeyRound, LayoutDashboard, LifeBuoy, ListChecks, Mail, MailX, Megaphone, Network, Radar, Receipt, ScrollText, Search, Send,
  Settings2, ShieldCheck, CalendarClock, SlidersHorizontal, Archive, Tags, Target, TrendingUp, UserCog, Users, Wallet, Webhook, Workflow, Globe, RefreshCcw, Database, Award, BookOpen, Filter, Tag, Bot, Inbox, Lightbulb, HeartPulse, Repeat, Shuffle, MessageCircle, Smartphone, Grid3x3,
} from 'lucide-react';
import type { PermissionRequirement } from '@/lib/permissions';
import { LeadNurturePerms, P } from '@/lib/permissions';

export interface MenuItem {
  key: string;
  /** i18n key under nav.* */
  label: string;
  to?: string;
  icon: LucideIcon;
  perm?: PermissionRequirement;
  /** Future module: shown disabled with a "coming soon" badge, never routed. */
  comingSoon?: boolean;
}

export interface MenuGroup { key: string; label: string; items: MenuItem[] }

export const DISCOVERY_VIEW: PermissionRequirement = P.DiscoveryView;
export const DISCOVERY_MANAGE: PermissionRequirement = P.DiscoveryManage;

export const menu: MenuGroup[] = [
  {
    key: 'overview', label: 'overview', items: [
      { key: 'exec', label: 'executiveDashboard', to: '/', icon: LayoutDashboard, perm: P.DashboardView },
      { key: 'salesDash', label: 'salesDashboard', to: '/dashboard/sales', icon: TrendingUp, perm: P.DashboardView },
      { key: 'mktDash', label: 'marketingDashboard', to: '/dashboard/marketing', icon: Gauge, perm: P.DashboardView },
      { key: 'projectDash', label: 'projectDashboard', to: '/dashboard/projects', icon: FolderKanban, perm: P.ProjectsView },
      { key: 'supportDash', label: 'supportDashboard', to: '/dashboard/support', icon: LifeBuoy, perm: P.TicketsView },
      { key: 'notifications', label: 'notifications', to: '/notifications', icon: Bell },
    ],
  },
  {
    key: 'discovery', label: 'discovery', items: [
      { key: 'campaigns', label: 'discoveryCampaigns', to: '/discovery/campaigns', icon: Radar, perm: DISCOVERY_VIEW },
      { key: 'results', label: 'discoveryResults', to: '/discovery/results', icon: ListChecks, perm: DISCOVERY_VIEW },
      { key: 'sources', label: 'discoverySources', to: '/discovery/sources', icon: Database, perm: P.DiscoveryManage },
      { key: 'leadScoring', label: 'leadScoring', to: '/settings/lead-scoring', icon: SlidersHorizontal, perm: P.SettingsManage },
      { key: 'leadAssignment', label: 'leadAssignment', to: '/settings/lead-assignment', icon: Shuffle, perm: LeadNurturePerms.LeadRulesManage },
    ],
  },
  {
    key: 'marketing', label: 'marketing', items: [
      { key: 'leads', label: 'leads', to: '/leads', icon: Target, perm: P.LeadsView },
      { key: 'mktCampaigns', label: 'campaigns', to: '/marketing/campaigns', icon: Megaphone, perm: P.CampaignsView },
      { key: 'segments', label: 'segments', to: '/marketing/segments', icon: Filter, perm: P.SegmentsManage },
      { key: 'nurture', label: 'nurtureSequences', to: '/marketing/nurture', icon: Repeat, perm: LeadNurturePerms.NurtureView },
      { key: 'mktTags', label: 'tags', to: '/marketing/tags', icon: Tag, perm: P.SegmentsManage },
      { key: 'templates', label: 'messageTemplates', to: '/messaging/templates', icon: Mail, perm: P.MessagingManage },
      { key: 'msgLogs', label: 'messageLogs', to: '/messaging/logs', icon: Send, perm: P.MessagingManage },
      { key: 'unsub', label: 'unsubscribes', to: '/messaging/unsubscribes', icon: MailX, perm: P.MessagingManage },
    ],
  },
  {
    key: 'sales', label: 'sales', items: [
      { key: 'customers', label: 'customers', to: '/customers', icon: Building2, perm: P.CustomersView },
      { key: 'contacts', label: 'contacts', to: '/contacts', icon: Contact, perm: P.CustomersView },
      { key: 'opps', label: 'opportunities', to: '/opportunities', icon: Briefcase, perm: P.OpportunitiesView },
      { key: 'tasks', label: 'myTasks', to: '/tasks', icon: CheckSquare, perm: P.TasksView },
      { key: 'activities', label: 'activities', to: '/activities', icon: CalendarClock, perm: { anyOf: [P.ActivitiesManage, P.TasksView] } },
      { key: 'renewals', label: 'renewals', to: '/renewals', icon: RefreshCcw, perm: P.RenewalsView },
    ],
  },
  {
    key: 'productsSales', label: 'productsSales', items: [
      { key: 'products', label: 'products', to: '/products', icon: Boxes, perm: P.ProductsView },
      { key: 'priceLists', label: 'priceLists', to: '/price-lists', icon: Tags, perm: P.ProductsView },
      { key: 'quotations', label: 'quotations', to: '/quotations', icon: FileText, perm: P.QuotationsView },
      { key: 'contracts', label: 'contracts', to: '/contracts', icon: FileSignature, perm: P.ContractsView },
      { key: 'payments', label: 'payments', to: '/payments', icon: Wallet, perm: P.PaymentsView },
      { key: 'receivables', label: 'receivables', to: '/receivables', icon: Receipt, perm: P.ReceivablesView },
    ],
  },
  {
    key: 'projects', label: 'projects', items: [
      { key: 'projects', label: 'projectsList', to: '/projects', icon: FolderKanban, perm: P.ProjectsView },
      { key: 'checklistTemplates', label: 'checklistTemplates', to: '/projects/checklist-templates', icon: ListChecks, perm: P.ProjectsTemplatesManage },
      { key: 'changeRequests', label: 'changeRequests', to: '/change-requests', icon: CalendarRange, perm: P.TicketsView },
    ],
  },
  {
    key: 'support', label: 'support', items: [
      { key: 'tickets', label: 'tickets', to: '/tickets', icon: LifeBuoy, perm: P.TicketsView },
      { key: 'sla', label: 'slaPolicies', to: '/sla-policies', icon: Globe, perm: P.TicketsView },
      { key: 'kb', label: 'knowledgeBase', to: '/kb', icon: BookOpen, perm: P.TicketsView },
      { key: 'customerSuccess', label: 'customerSuccess', to: '/customer-success', icon: HeartPulse, perm: P.CustomerSuccessView },
    ],
  },
  {
    key: 'ai', label: 'ai', items: [
      { key: 'aiChat', label: 'aiChat', to: '/ai', icon: Bot, perm: P.AiUse },
      { key: 'aiActions', label: 'aiActions', to: '/ai/actions', icon: Inbox, perm: P.AiUse },
      { key: 'aiInsights', label: 'aiInsights', to: '/ai/insights', icon: Lightbulb, perm: P.AiUse },
      { key: 'aiSettings', label: 'aiSettings', to: '/ai/settings', icon: Settings2, perm: [P.AiUse, P.AiSettingsManage] },
    ],
  },
  {
    key: 'automation', label: 'automation', items: [
      { key: 'workflows', label: 'workflows', to: '/automation/workflows', icon: Workflow, perm: P.AutomationView },
      { key: 'executions', label: 'executions', to: '/automation/executions', icon: History, perm: P.AutomationView },
      { key: 'providers', label: 'providers', to: '/messaging/providers', icon: Bell, perm: P.MessagingManage },
      { key: 'emailPlatform', label: 'emailPlatform', to: '/email', icon: AtSign, perm: P.MessagingManage },
      { key: 'zaloOa', label: 'zaloOa', to: '/messaging/zalo', icon: MessageCircle, perm: P.MessagingManage },
      { key: 'smsSpend', label: 'smsSpend', to: '/messaging/sms', icon: Smartphone, perm: P.MessagingManage },
    ],
  },
  {
    key: 'reports', label: 'reports', items: [{ key: 'reports', label: 'reports', to: '/reports', icon: BarChart3, perm: { anyOf: [P.DashboardView, P.ReceivablesView, P.ProjectsView, P.TicketsView, P.ContractsView] } }],
  },
  {
    key: 'system', label: 'system', items: [
      { key: 'users', label: 'users', to: '/system/users', icon: Users, perm: P.UsersView },
      { key: 'roles', label: 'roles', to: '/system/roles', icon: ShieldCheck, perm: P.RolesManage },
      { key: 'departments', label: 'departments', to: '/system/departments', icon: Network, perm: P.UsersView },
      { key: 'holidays', label: 'holidays', to: '/system/holidays', icon: CalendarDays, perm: P.SettingsManage },
      { key: 'workspaceSettings', label: 'workspaceSettings', to: '/system/workspace', icon: Archive, perm: P.SettingsManage },
      { key: 'skillMatrix', label: 'skillMatrix', to: '/system/skill-matrix', icon: Grid3x3, perm: P.SkillsView },
      { key: 'skills', label: 'skills', to: '/system/skills', icon: Award, perm: P.UsersView },
      { key: 'audit', label: 'auditLogs', to: '/system/audit-logs', icon: ScrollText, perm: P.AuditView },
      { key: 'apps', label: 'integrationApps', to: '/integration/applications', icon: KeyRound, perm: P.IntegrationManage },
      { key: 'requests', label: 'integrationRequests', to: '/integration/requests', icon: ClipboardList, perm: P.IntegrationManage },
      { key: 'sync', label: 'syncLogs', to: '/integration/sync-logs', icon: GitBranch, perm: P.IntegrationManage },
      { key: 'webhooks', label: 'webhookEvents', to: '/integration/webhook-events', icon: Webhook, perm: P.IntegrationManage },
      { key: 'apiDocs', label: 'integrationDocs', to: '/integration/docs', icon: BookOpen, perm: P.IntegrationManage },
    ],
  },
];

/**
 * Menu groups the user can see: items filtered by permission; a group is shown only when it still has items and
 * either one of them is a real (routed) entry or all of them are "coming soon" placeholders.
 */
export function visibleMenuGroups(groups: MenuGroup[], can: (perm: MenuItem['perm']) => boolean): MenuGroup[] {
  return groups
    .map((g) => ({ ...g, items: g.items.filter((i) => i.comingSoon || can(i.perm)) }))
    .filter((g) => g.items.length > 0 && (g.items.some((i) => !i.comingSoon) || g.items.every((i) => i.comingSoon)));
}

// re-exported to keep icon imports tree-shaken in one place
export const icons = { Search, Settings2, UserCog, Megaphone };
