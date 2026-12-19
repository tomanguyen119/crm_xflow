/** Mirrors backend Delivery/DeliveryDashboardService.cs and Delivery/PortalProjectOverviewService.cs. */
export interface CountByKey { key: string | null; count: number }
export interface DelayedProject {
  id: number; code: string; name: string; customerName: string; status: string; progressPercent: number; healthStatus: string;
  plannedEndDate: string | null; overdueTasks: number;
}
export interface WorkloadRow { userId: number | null; fullName: string | null; openTasks: number; overdueTasks: number; projects: number }
export interface ProjectDashboardKpis {
  inProgress: number; late: number; averageProgress: number | null; completed: number; completedOnTime: number; onTimeRate: number | null;
  acceptanceApproved: number; acceptanceDecided: number; acceptanceRate: number | null; pendingAcceptance: number;
  byStatus: CountByKey[]; byProductLine: CountByKey[]; workload: WorkloadRow[];
  /** Budget vs actual cost of the open projects; null without projects.costs.view. */
  costs?: ProjectCostKpis | null;
}
export interface ProjectCostKpis {
  projects: number; budgetedProjects: number; budget: number | null; actualCost: number; budgetedActualCost: number; variance: number | null;
  budgetUsedPercent: number | null; overBudgetProjects: number;
}
export interface SupportDashboardKpis {
  new: number; processing: number; slaOverdue: number; open: number;
  averageFirstResponseHoursLast30Days: number | null; averageResolutionHoursLast30Days: number | null;
  averageCsatLast90Days: number | null; csatResponsesLast90Days: number;
  openByProductLine: CountByKey[]; openByType: CountByKey[]; openByPriority: CountByKey[]; scopeAssigneeUserId: number | null;
  onTimeResolutionRateLast30Days?: number | null; resolvedOnTimeLast30Days?: number; resolvedLast30Days?: number;
}
export interface DeliveryDashboard {
  delayedProjects: DelayedProject[]; pendingCustomerApprovals: number; pendingDataReviews: number;
  slaComplianceLast30Days: number | null; ticketsResolvedLast30Days: number;
  projects: ProjectDashboardKpis | null; support: SupportDashboardKpis | null;
}

export interface PortalProjectProgress {
  projectId: number; code: string; name: string; status: string; progressPercent: number;
  currentPhaseCode: string | null; currentPhaseName: string | null;
  tasksTotal: number; tasksInProgress: number; tasksDone: number; tasksWaitingCustomer: number; tasksOverdue: number;
}
export interface PortalMilestone {
  kind: 'MILESTONE' | 'APPROVAL'; id: number; projectId: number; projectName: string; title: string; approvalType: string | null;
  date: string | null; isOverdue: boolean;
}
export interface PortalProjectOverview { projects: PortalProjectProgress[]; upcomingMilestones: PortalMilestone[] }
