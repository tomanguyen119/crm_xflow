import type { Tone } from '@/components/ui/Badge';

/** Development bug workflow, mirrored from backend BugCodes.cs (migration 1130). */
export const BugStatuses = ['NEW', 'CONFIRMED', 'IN_PROGRESS', 'FIXED', 'VERIFIED', 'CLOSED', 'REJECTED', 'DUPLICATE'] as const;
export type BugStatus = (typeof BugStatuses)[number];
export const BugSeverities = ['CRITICAL', 'HIGH', 'MEDIUM', 'LOW'] as const;
/** A bug in one of these statuses needs no more work: no ticket can be linked to it. */
export const TerminalBugStatuses: readonly string[] = ['CLOSED', 'REJECTED', 'DUPLICATE'];
/** Ticket types that describe development work, not a defect (they become change requests, never bugs). */
export const NonDefectTicketTypes: readonly string[] = ['CHANGE_REQUEST', 'FEATURE_REQUEST', 'UPGRADE'];

export interface BugTicketLink {
  bugId: number; bugCode: string; bugTitle: string; bugStatus: string; bugSeverity: string; fixVersion?: string | null;
  ticketId: number; ticketCode: string; ticketTitle: string; ticketStatus: string; ticketPriority: string; customerId: number; customerName: string;
  ticketAssigneeName?: string | null; linkedAt: string; linkedByName?: string | null;
}

export interface BugHistoryEntry {
  id: number; field: string; oldValue?: string | null; newValue?: string | null; note?: string | null; changedByName?: string | null; changedAt: string;
}

export interface BugListItem {
  id: number; code: string; title: string; productId?: number | null; productName?: string | null; moduleId?: number | null; moduleName?: string | null;
  affectedVersion?: string | null; severity: string; status: string; assigneeUserId?: number | null; assigneeName?: string | null; fixVersion?: string | null;
  ticketCount: number; openTicketCount: number; createdAt: string; updatedAt?: string | null;
}

export interface Bug extends Omit<BugListItem, 'ticketCount' | 'openTicketCount'> {
  description: string; stepsToReproduce?: string | null; productLine?: string | null; duplicateOfBugId?: number | null; duplicateOfCode?: string | null;
  resolutionNote?: string | null; fixedAt?: string | null; verifiedAt?: string | null; closedAt?: string | null; createdByName?: string | null; rowVersion: string;
  nextStatuses: string[]; tickets: BugTicketLink[]; history: BugHistoryEntry[];
}

export const isTerminalBug = (status: string | null | undefined) => !!status && TerminalBugStatuses.includes(status);
export const isDefectTicket = (ticketType: string | null | undefined) => !!ticketType && !NonDefectTicketTypes.includes(ticketType);

/** Same rule as BugWorkflow.RequiresNote: rejecting, failing a verification and reopening a finished bug need a note. */
export function bugTransitionNeedsNote(from: string, to: string): boolean {
  return to === 'REJECTED' || (to === 'IN_PROGRESS' && (from === 'FIXED' || from === 'VERIFIED')) || TerminalBugStatuses.includes(from);
}

export function bugTone(status: string | null | undefined): Tone {
  switch (status) {
    case 'NEW': return 'brand';
    case 'CONFIRMED': case 'IN_PROGRESS': return 'info';
    case 'FIXED': return 'warning';
    case 'VERIFIED': return 'success';
    case 'REJECTED': return 'danger';
    default: return 'neutral';
  }
}

export interface BugTransitionInput { note: string; fixVersion: string; duplicateOfBugId: number | null }

/** Client-side check of a status change (the server re-validates); returns field → i18n key of the problem. */
export function bugTransitionErrors(from: string, to: string, v: BugTransitionInput, currentFixVersion?: string | null): Record<string, string> {
  const e: Record<string, string> = {};
  if (bugTransitionNeedsNote(from, to) && !v.note.trim()) e.note = 'supportX.noteRequired';
  if (to === 'FIXED' && !v.fixVersion.trim() && !currentFixVersion) e.fixVersion = 'supportX.fixVersionRequired';
  if (to === 'DUPLICATE' && !v.duplicateOfBugId) e.duplicateOfBugId = 'supportX.duplicateRequired';
  return e;
}

export function bugTransitionBody(to: string, v: BugTransitionInput) {
  return {
    status: to, note: v.note.trim() || null, fixVersion: v.fixVersion.trim() || null,
    duplicateOfBugId: to === 'DUPLICATE' ? v.duplicateOfBugId : null,
  };
}
