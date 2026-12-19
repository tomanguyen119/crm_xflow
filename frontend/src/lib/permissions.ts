/** Permission codes mirrored from backend Codes.cs (Permissions class). */
export const P = {
  DashboardView: 'dashboard.view',
  LeadsView: 'leads.view', LeadsCreate: 'leads.create', LeadsUpdate: 'leads.update', LeadsDelete: 'leads.delete',
  LeadsAssign: 'leads.assign', LeadsImport: 'leads.import', LeadsConvert: 'leads.convert',
  CustomersView: 'customers.view', CustomersCreate: 'customers.create', CustomersUpdate: 'customers.update', CustomersDelete: 'customers.delete',
  OpportunitiesView: 'opportunities.view', OpportunitiesCreate: 'opportunities.create', OpportunitiesUpdate: 'opportunities.update', OpportunitiesDelete: 'opportunities.delete',
  OpportunitiesReopen: 'opportunities.reopen', ActivitiesManage: 'activities.manage', TasksView: 'tasks.view', TasksManage: 'tasks.manage',
  ProductsView: 'products.view', ProductsManage: 'products.manage',
  QuotationsView: 'quotations.view', QuotationsCreate: 'quotations.create', QuotationsUpdate: 'quotations.update',
  QuotationsApprove: 'quotations.approve', QuotationsSend: 'quotations.send',
  ContractsView: 'contracts.view', ContractsCreate: 'contracts.create', ContractsUpdate: 'contracts.update',
  ContractsApprove: 'contracts.approve', ContractsSign: 'contracts.sign', ContractsAcceptance: 'contracts.acceptance',
  RenewalsView: 'renewals.view', RenewalsManage: 'renewals.manage', RenewalsTermsManage: 'renewals.terms.manage',
  PaymentsView: 'payments.view', PaymentsRecord: 'payments.record', PaymentsConfirm: 'payments.confirm', ReceivablesView: 'receivables.view',
  IntegrationManage: 'integration.manage', TrialsManage: 'trials.manage', LicensesManage: 'licenses.manage',
  AutomationView: 'automation.view', AutomationManage: 'automation.manage', AutomationApprove: 'automation.approve',
  MessagingManage: 'messaging.manage',
  DiscoveryView: 'discovery.view', DiscoveryManage: 'discovery.manage',
  ProjectsView: 'projects.view', ProjectsManage: 'projects.manage', ProjectsTasksUpdate: 'projects.tasks.update', ProjectsTemplatesManage: 'projects.templates.manage',
  ProjectsCostsView: 'projects.costs.view', ProjectsCostsManage: 'projects.costs.manage',
  TicketsView: 'tickets.view', TicketsManage: 'tickets.manage', TicketsAssign: 'tickets.assign', ChangeRequestsManage: 'change_requests.manage', ChangeRequestsApprove: 'change_requests.approve',
  SlaManage: 'sla.manage', KbManage: 'kb.manage', BugsView: 'bugs.view', BugsManage: 'bugs.manage',
  CustomerSuccessView: 'customer_success.view', CustomerSuccessManage: 'customer_success.manage',
  PortalAccess: 'portal.access', PortalApprove: 'portal.approve', PortalTickets: 'portal.tickets',
  CampaignsView: 'campaigns.view', CampaignsManage: 'campaigns.manage', CampaignsApprove: 'campaigns.approve', SegmentsManage: 'segments.manage',
  AiUse: 'ai.use', AiActionsConfirm: 'ai.actions.confirm', AiSettingsManage: 'ai.settings.manage', AiAgentsManagement: 'ai.agents.management',
  UsersView: 'users.view', UsersManage: 'users.manage', RolesManage: 'roles.manage', AuditView: 'audit.view', SettingsManage: 'settings.manage',
  SkillsView: 'skills.view', SkillsManage: 'skills.manage',
} as const;

/** Lead intake enrichment, merge, assignment rules and nurture sequences (backend LeadNurturePermissions). */
export const LeadNurturePerms = {
  LeadsMerge: 'leads.merge', LeadRulesManage: 'leads.rules.manage', NurtureView: 'nurture.view', NurtureManage: 'nurture.manage', NurtureEnroll: 'nurture.enroll',
} as const;

export type PermissionCode = (typeof P)[keyof typeof P];

export type PermissionRequirement = string | string[] | { anyOf: string[] } | undefined;

/**
 * Returns true when the granted permission list satisfies `required`.
 * - string: that permission is required
 * - string[]: all listed permissions are required
 * - { anyOf }: at least one is required
 * Granted entries may be wildcards: "*" (everything) or "module.*".
 */
export function hasPermission(granted: readonly string[] | undefined | null, required: PermissionRequirement): boolean {
  if (required === undefined) return true;
  if (!granted || granted.length === 0) return false;
  const set = new Set(granted.map((g) => g.toLowerCase()));
  const one = (perm: string) => {
    const p = perm.toLowerCase();
    if (set.has('*') || set.has(p)) return true;
    const dot = p.indexOf('.');
    return dot > 0 && set.has(`${p.slice(0, dot)}.*`);
  };
  if (typeof required === 'string') return one(required);
  if (Array.isArray(required)) return required.every(one);
  return required.anyOf.some(one);
}
