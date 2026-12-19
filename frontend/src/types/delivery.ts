/** Shapes of the delivery module (projects, portal, support) as returned by the backend (camelCase). */
export interface ProjectListItem {
  id: number; code: string; name: string; customerId: number; customerName: string; contractId?: number | null; contractCode?: string | null;
  productLine?: string | null; status: string; startDate?: string | null; plannedEndDate?: string | null; projectManagerId?: number | null;
  projectManagerName?: string | null; progressPercent: number; healthStatus: string; overdueTasks: number; waitingCustomerTasks: number;
}
export interface Project extends ProjectListItem {
  productId?: number | null; productName?: string | null; scope?: string | null; actualEndDate?: string | null; baselineSetAt?: string | null;
  projectManagerEmail?: string | null; budget?: number | null; customerSummary?: string | null; createdAt?: string;
  warrantyEndDate?: string | null; maintenanceEndDate?: string | null; rowVersion?: string;
}
export interface ProjectPhase { id: number; code: string; name: string; sortOrder: number; taskCount: number; doneCount: number; startDate?: string | null; dueDate?: string | null }
export interface ProjectMember { userId: number; fullName: string; email?: string; title?: string | null; projectRole: string; /** staff only (not returned to the customer portal) */ allocationPercent?: number }
export interface ProjectTask {
  id: number; projectId: number; phaseId?: number | null; phaseCode?: string | null; parentTaskId?: number | null; wbsCode?: string | null; sortOrder: number;
  title: string; description?: string | null; skillCode?: string | null; assigneeUserId?: number | null; assigneeName?: string | null;
  reviewerUserId?: number | null; approverUserId?: number | null; collaboratorIdsCsv?: string | null; startDate?: string | null; dueDate?: string | null;
  baselineStartDate?: string | null; baselineDueDate?: string | null; actualStartDate?: string | null; actualEndDate?: string | null;
  priority: string; status: string; progressPercent: number; isMilestone: boolean; isCustomerVisible: boolean; requiresCustomerApproval: boolean;
  approvalType?: string | null; checklistJson?: string | null; internalNote?: string | null; rowVersion?: string; isOverdue?: boolean;
}
export interface ProjectApproval {
  id: number; taskId?: number | null; approvalType: string; title: string; content?: string | null; fileId?: number | null; fileVersionNo?: number | null;
  status: string; requestedAt: string; requestedByName?: string; respondedAt?: string | null; respondedByName?: string | null; responseNote?: string | null;
  fileName?: string | null; previousApprovalId?: number | null; reminderCount?: number; lastRemindedAt?: string | null;
}
export interface ProjectDetail { project: Project; phases: ProjectPhase[]; members: ProjectMember[]; tasks: ProjectTask[]; approvals: ProjectApproval[] }

export interface GanttBar {
  id: number; parentId?: number | null; phaseCode?: string | null; title: string; start: string; end: string; baselineStart?: string | null; baselineEnd?: string | null;
  progress: number; status: string; isMilestone: boolean; isCritical: boolean; totalFloatDays: number; isDelayed: boolean; assigneeName?: string | null;
}
export interface GanttLink { predecessorId: number; successorId: number; type: string; lagDays: number }
export interface GanttData { bars: GanttBar[]; links: GanttLink[]; projectStart?: string | null; projectEnd?: string | null; baselineEnd?: string | null; criticalTaskCount?: number; delayedTaskCount?: number }

export interface Attachment { id: number; fileName: string; contentType?: string; sizeBytes?: number; scanStatus?: string }
export interface Comment {
  id: number; taskId?: number | null; parentId?: number | null; authorUserId?: number | null; authorName?: string | null; authorType?: string | null;
  body: string; isInternal?: boolean; createdAt: string; editedAt?: string | null; attachmentsJson?: string | null; mentionUserIdsCsv?: string | null;
}
export interface DataSubmission {
  id: number; fileId: number; fileName: string; contentType?: string; sizeBytes?: number; fileVersionNo?: number; scanStatus?: string; category: string; title: string;
  note?: string | null; status: string; reviewNote?: string | null; reviewedByName?: string | null; reviewedAt?: string | null; submittedByName?: string; submittedAt: string;
  /** Version of the submission in its correction chain (1 = first submission). */
  versionNo: number; versionCount: number; rootSubmissionId: number; previousSubmissionId?: number | null; canResubmit: boolean;
}
export interface DataSubmissionVersion {
  id: number; versionNo: number; previousSubmissionId?: number | null; supersededById?: number | null; supersededAt?: string | null; fileId: number; fileName: string;
  contentType?: string; sizeBytes?: number; scanStatus?: string; category: string; title: string; note?: string | null; status: string; reviewNote?: string | null;
  reviewedByName?: string | null; reviewedAt?: string | null; submittedByName?: string; submittedAt: string;
}
export interface DataSubmissionAction {
  id: number; submissionId: number; versionNo: number; action: 'SUBMITTED' | 'RESUBMITTED' | 'REVIEWED'; fromStatus?: string | null; toStatus: string;
  note?: string | null; internalNote?: string | null; fileId?: number | null; fileName?: string | null; actorName: string; actorType: string; createdAt: string;
}
export interface DataSubmissionHistory { rootSubmissionId: number; versions: DataSubmissionVersion[]; history: DataSubmissionAction[] }
export interface StaffSuggestion { userId: number; fullName: string; skillCode?: string | null; skillLevel: number; yearsOfExperience?: number | null; openTasks: number; activeProjects: number; score: number; reason: string;
  overdueTasks?: number; allocationPercent?: number; productLineLevel?: number | null; isProjectMember?: boolean; productLine?: string | null }

export interface TicketListItem {
  id: number; code: string; customerId: number; customerName: string; productLine?: string | null; ticketType: string; title: string; impact: string; priority: string;
  status: string; channel: string; assigneeUserId?: number | null; assigneeName?: string | null; firstResponseDueAt?: string | null; resolutionDueAt?: string | null;
  firstRespondedAt?: string | null; resolvedAt?: string | null; closedAt?: string | null; responseBreached: boolean; resolutionBreached: boolean; reopenCount: number;
  createdAt: string; updatedAt?: string | null; agreedDueDate?: string | null;
}
export interface Ticket extends TicketListItem {
  contractId?: number | null; contractCode?: string | null; projectId?: number | null; projectCode?: string | null; productId?: number | null; productName?: string | null;
  softwareVersion?: string | null; description: string; requesterUserId?: number | null; requesterName?: string | null; slaPolicyId?: number | null; slaPolicyName?: string | null;
  scopeDecision?: string | null; scopeNote?: string | null; linkedProjectTaskId?: number | null; satisfactionScore?: number | null; satisfactionNote?: string | null; rowVersion?: string;
  supportPackage?: string | null;
}
export interface TicketHistory { id?: number; field: string; oldValue?: string | null; newValue?: string | null; note?: string | null; changedByName?: string | null; changedAt: string }
export interface ChangeRequest {
  id: number; code: string; ticketId?: number | null; ticketCode?: string | null; customerId?: number; customerName?: string; projectId?: number | null; title: string; status: string;
  description?: string | null; estimatedEffortDays?: number | null; estimatedCost?: number | null; isBillable: boolean; quotationId?: number | null; createdAt?: string;
  kind?: string | null;
}
export interface TicketDetail { ticket: Ticket; comments: Comment[]; history: TicketHistory[]; changeRequests: ChangeRequest[] }

export interface SlaPolicy {
  id: number; name: string; contractId?: number | null; contractCode?: string | null; productLine?: string | null; ticketType?: string | null; priority: string;
  firstResponseMinutes: number; resolutionMinutes: number; businessHoursOnly: boolean; warningPercent: number; isActive: boolean; supportPackage?: string | null;
  productId?: number | null; productCode?: string | null; productName?: string | null;
  rowVersion?: string;
}
export interface KbArticle { id: number; title: string; body?: string; excerpt?: string; productLine?: string | null; tags?: string | null; isPublic: boolean; status: string; viewCount: number; createdAt?: string; updatedAt?: string | null }

export interface PortalDashboard {
  customerName: string;
  projects: { id: number; code: string; name: string; productLine?: string | null; status: string; progressPercent: number; healthStatus: string; startDate?: string | null; plannedEndDate?: string | null; customerSummary?: string | null; projectManagerName?: string | null }[];
  pendingApprovals: { id: number; projectId: number; projectName: string; approvalType: string; title: string; requestedAt: string }[];
  openTickets: number; ticketsWaitingForYou: number;
  contracts: { id: number; code: string; contractNumber?: string | null; title: string; status: string; warrantyEndDate?: string | null; maintenanceEndDate?: string | null }[];
  openReceivables: { paymentScheduleId: number; contractCode: string; installmentName: string; remainingAmount: number; dueDate?: string | null; isOverdue: boolean }[];
}
