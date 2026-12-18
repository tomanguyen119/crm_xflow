/** Change request workflow — mirrors ChangeRequestWorkflow and SupportService.UpdateChangeRequestAsync on the API. */
export const CR_TRANSITIONS: Readonly<Record<string, readonly string[]>> = {
  DRAFT: ['ESTIMATED', 'QUOTED', 'APPROVED', 'REJECTED', 'CANCELLED'],
  ESTIMATED: ['DRAFT', 'QUOTED', 'APPROVED', 'REJECTED', 'CANCELLED'],
  QUOTED: ['ESTIMATED', 'APPROVED', 'REJECTED', 'CANCELLED'],
  APPROVED: ['IN_PROGRESS', 'CANCELLED'],
  IN_PROGRESS: ['DONE', 'CANCELLED'],
  REJECTED: ['DRAFT', 'CANCELLED'],
  DONE: [],
  CANCELLED: [],
};

export const isCrClosed = (s: string) => s === 'DONE' || s === 'CANCELLED';
/** Approved / in progress: the billing basis (billable flag, quotation) is frozen. */
export const isCrCommitted = (s: string) => s === 'APPROVED' || s === 'IN_PROGRESS';
/** Billable ↔ free can only change while DRAFT or ESTIMATED. */
export const isCrDecisionPhase = (s: string) => s === 'DRAFT' || s === 'ESTIMATED';
export const crStatusNeedsReason = (to: string) => to === 'REJECTED' || to === 'CANCELLED';

/** Statuses the editor may offer: the current one first, then the allowed targets (APPROVED only with change_requests.approve). */
export function crStatusOptions(current: string, canApprove: boolean): string[] {
  const next = (CR_TRANSITIONS[current] ?? []).filter((s) => canApprove || s !== 'APPROVED');
  return [current, ...next];
}

export interface CrOriginal { status: string; isBillable: boolean; quotationId?: number | null }
export interface CrEdit { status: string; isBillable: boolean; quotationId: number | null; reason: string }

export type CrIssueKey =
  | 'changeRequests.reasonRequired' | 'changeRequests.reasonTooLong' | 'changeRequests.quotedNeedsQuotation' | 'changeRequests.approveForbidden'
  | 'changeRequests.freeForbidden' | 'changeRequests.billingLocked' | 'changeRequests.committedLocked' | 'changeRequests.invalidTransition';

export interface CrEditState {
  closed: boolean;
  /** billable checkbox editable */
  billingEditable: boolean;
  /** quotation picker editable */
  quotationEditable: boolean;
  /** reason input shown (and required) */
  reasonRequired: boolean;
  errors: Partial<Record<'status' | 'isBillable' | 'quotationId' | 'reason', CrIssueKey>>;
}

/** What the edit dialog may change and why a save would be refused, from the stored request and the edited values. */
export function crEditState(orig: CrOriginal, v: CrEdit, canApprove: boolean): CrEditState {
  const closed = isCrClosed(orig.status);
  const statusChanged = v.status !== orig.status;
  const toFree = orig.isBillable && !v.isBillable;
  const billingChanged = v.isBillable !== orig.isBillable;
  const committed = isCrCommitted(orig.status);
  const errors: CrEditState['errors'] = {};
  if (statusChanged && !(CR_TRANSITIONS[orig.status] ?? []).includes(v.status)) errors.status = 'changeRequests.invalidTransition';
  else if (statusChanged && v.status === 'APPROVED' && !canApprove) errors.status = 'changeRequests.approveForbidden';
  if (billingChanged) {
    if (committed) errors.isBillable = 'changeRequests.committedLocked';
    else if (!isCrDecisionPhase(orig.status)) errors.isBillable = 'changeRequests.billingLocked';
    else if (toFree && !canApprove) errors.isBillable = 'changeRequests.freeForbidden';
  }
  if (committed && (v.quotationId ?? null) !== (orig.quotationId ?? null)) errors.quotationId = 'changeRequests.committedLocked';
  else if (v.status === 'QUOTED' && !v.quotationId) errors.quotationId = 'changeRequests.quotedNeedsQuotation';
  const reasonRequired = (statusChanged && crStatusNeedsReason(v.status)) || toFree;
  const reason = v.reason.trim();
  if (reasonRequired && !reason) errors.reason = 'changeRequests.reasonRequired';
  else if (reason.length > 1000) errors.reason = 'changeRequests.reasonTooLong';
  return {
    closed,
    billingEditable: !closed && isCrDecisionPhase(orig.status) && (!orig.isBillable || canApprove),
    quotationEditable: !closed && !committed,
    reasonRequired,
    errors,
  };
}
