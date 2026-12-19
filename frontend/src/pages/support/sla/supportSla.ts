/** Support / SLA improvements (migration 0950): codes, DTOs and pure helpers shared by the staff and portal screens. */

export const SupportPackages = ['BASIC', 'STANDARD', 'PREMIUM'] as const;
export const ChangeRequestKinds = ['CHANGE', 'UPGRADE_PROJECT'] as const;
export const ClosedTicketStatuses = ['RESOLVED', 'WAITING_CONFIRMATION', 'CLOSED'];

export interface ContractSupportPackage {
  contractId: number; code: string; status: string; supportPackage?: string | null; warrantyEndDate?: string | null; maintenanceEndDate?: string | null;
  coverageActive: boolean; policyCount: number;
}

export interface DueDateProposal {
  id: number; ticketId: number; proposedDate: string; reason: string; status: 'PENDING' | 'ACCEPTED' | 'DECLINED' | 'WITHDRAWN' | 'SUPERSEDED';
  proposedByName?: string | null; proposedAt: string; respondedByName?: string | null; respondedAt?: string | null; responseChannel?: 'PORTAL' | 'STAFF' | null;
  customerContact?: string | null; responseNote?: string | null;
}

export interface TicketConversion {
  id: number; ticketId: number; ticketCode: string; ticketTitle: string; ticketStatus: string; targetType: 'OPPORTUNITY' | 'CHANGE_REQUEST' | 'BUG'; targetId: number;
  targetCode?: string | null; targetTitle?: string | null; targetStatus?: string | null; targetKind?: string | null; note?: string | null; createdByName?: string | null; createdAt: string;
}

/** yyyy-MM-dd part of an ISO date/datetime returned by the API (DATE columns come back as midnight). */
export const dateOnly = (v: string | null | undefined): string => (v ? v.slice(0, 10) : '');

/** The single pending proposal, if any (the API keeps at most one). */
export const pendingProposal = (list: DueDateProposal[] | undefined): DueDateProposal | undefined => list?.find((p) => p.status === 'PENDING');

/** Agreed deadline passed (Vietnam calendar day `today`) while the ticket is still being handled. */
export function isAgreedOverdue(agreedDueDate: string | null | undefined, status: string, today: string): boolean {
  const d = dateOnly(agreedDueDate);
  return !!d && d < today && !ClosedTicketStatuses.includes(status);
}

/** Client-side check of a proposal form; returns i18n keys (namespace supportSla) per field. */
export function proposalErrors(v: { proposedDate: string; reason: string }, today: string): { proposedDate?: string; reason?: string } {
  const e: { proposedDate?: string; reason?: string } = {};
  if (!v.proposedDate) e.proposedDate = 'validation.required';
  else if (v.proposedDate < today) e.proposedDate = 'supportSla.datePast';
  if (!v.reason.trim()) e.reason = 'validation.required';
  else if (v.reason.length > 1000) e.reason = 'supportSla.tooLong';
  return e;
}

export const proposalTone = (s: DueDateProposal['status']) =>
  s === 'ACCEPTED' ? 'success' : s === 'DECLINED' ? 'danger' : s === 'PENDING' ? 'warning' : 'neutral';
