import type { Tone } from '@/components/ui/Badge';

/** Codes mirrored from backend RenewalRules.cs (migration 0930_Renewals.sql). */
export const RenewalStatuses = ['OPEN', 'CONTACTED', 'QUOTED', 'AWAITING_PAYMENT', 'WON', 'LOST'] as const;
export const ActiveRenewalStatuses = ['OPEN', 'CONTACTED', 'QUOTED', 'AWAITING_PAYMENT'] as const;
export const TermTypes = ['LICENSE_MAINTENANCE', 'HOSTING', 'SUPPORT', 'WARRANTY', 'OTHER'] as const;
/** When an accepted renewal extends the term (setting renewals.extension, migration 1131). */
export const ExtendOnModes = ['PAYMENT', 'ACCEPTANCE'] as const;
export type ExtendOn = (typeof ExtendOnModes)[number];
/** Payment progress of the renewal contract (backend RenewalPaymentStatuses). */
export type RenewalPaymentStatus = 'NONE' | 'UNPAID' | 'PARTIAL' | 'OVERDUE' | 'PAID';
export const BillingCycles = ['MONTHLY', 'QUARTERLY', 'SEMI_ANNUAL', 'ANNUAL', 'BIENNIAL', 'TRIENNIAL'] as const;
export const RenewalChannels = ['CALL', 'EMAIL', 'ZALO', 'SMS', 'MEETING', 'OTHER'] as const;
export const RenewalResponses = ['INTERESTED', 'NEEDS_TIME', 'PRICE_CONCERN', 'AGREED', 'DECLINED', 'NO_RESPONSE'] as const;
export const RenewalWindows = [30, 60, 90] as const;
/** Pseudo case status of the expiring list: terms without a renewal case yet. */
export const NO_CASE = 'NONE';

export type RenewalStatus = (typeof RenewalStatuses)[number];
export type TermType = (typeof TermTypes)[number];

export interface ServiceTerm {
  id: number; contractId: number; contractCode?: string | null; contractTitle?: string | null; contractStatus?: string | null; contractOwnerUserId?: number | null;
  customerId: number; customerName?: string | null; termType: TermType; name: string; productId?: number | null; productName?: string | null; productLine?: string | null;
  startDate: string; endDate: string; renewalPrice?: number | null; vatPercent: number; currency: string; billingCycle?: string | null;
  status: 'ACTIVE' | 'CANCELLED'; source: 'CONTRACT' | 'MANUAL' | 'RENEWAL'; notes?: string | null; cancelReason?: string | null; daysRemaining: number;
  caseId?: number | null; caseCode?: string | null; caseStatus?: RenewalStatus | null; caseOwnerUserId?: number | null; caseOwnerName?: string | null; rowVersion?: string | null;
}

export interface RenewalLog {
  id: number; logType: string; channel?: string | null; response?: string | null; fromStatus?: string | null; toStatus?: string | null; note?: string | null;
  quotationId?: number | null; occurredAt: string; createdBy?: number | null; createdByName?: string | null;
}

export interface RenewalCase {
  id: number; code: string; serviceTermId: number; termName?: string | null; termStatus?: string | null; termEndDate: string; currentTermEndDate?: string | null;
  renewalPrice?: number | null; billingCycle?: string | null; currency: string; contractId: number; contractCode?: string | null; contractTitle?: string | null;
  customerId: number; customerName?: string | null; caseType: TermType; productName?: string | null; productLine?: string | null; daysRemaining: number;
  status: RenewalStatus; ownerUserId?: number | null; ownerName?: string | null; quotationId?: number | null; quotationCode?: string | null; quotationStatus?: string | null;
  quotationTotal?: number | null; renewalContractId?: number | null; renewalContractCode?: string | null; proposedPeriods?: number | null; proposedMonths?: number | null;
  proposedUnitPrice?: number | null; newEndDate?: string | null; lastContactAt?: string | null; lastResponse?: string | null; nextFollowUpDate?: string | null;
  lostReason?: string | null; closedAt?: string | null; expiredAt?: string | null; createdAt: string; logs?: RenewalLog[] | null;
  extendOn?: ExtendOn | null; acceptedAt?: string | null; renewalContractStatus?: string | null; renewalContractTotal?: number | null; paidAmount?: number | null;
  installmentCount?: number | null; paidInstallmentCount?: number | null; nextDueDate?: string | null; paymentStatus?: RenewalPaymentStatus | null;
}

export interface RenewalSettings { daysBefore: number[]; daysAfter: number[]; windowDays: number; lookbackDays: number; updatedAt?: string | null }

/** GET/PUT renewals/settings/extension (own ETag / If-Match). */
export interface RenewalExtension { extendOn: ExtendOn; updatedAt?: string | null; updatedBy?: number | null }

export const caseTone: Record<RenewalStatus, Tone> = { OPEN: 'brand', CONTACTED: 'info', QUOTED: 'warning', AWAITING_PAYMENT: 'warning', WON: 'success', LOST: 'danger' };

export const paymentTone: Record<RenewalPaymentStatus, Tone> = { NONE: 'neutral', UNPAID: 'warning', PARTIAL: 'info', OVERDUE: 'danger', PAID: 'success' };

/** Statuses a user may set by hand (RenewalWorkflow): WON is reached only through acceptance / payment; an awaiting-payment case can only be lost. */
export function manualStatusOptions(status: string): string[] {
  if (status === 'LOST') return ['OPEN'];
  if (status === 'AWAITING_PAYMENT') return ['LOST'];
  return ['CONTACTED', 'LOST'].filter((s) => s !== status);
}

/** Urgency colour of the days left before the end date (negative = expired). */
export function daysTone(days: number): Tone {
  if (days < 0) return 'danger';
  if (days <= 7) return 'warning';
  if (days <= 30) return 'info';
  return 'neutral';
}

export const isActiveCase = (s: string | null | undefined) => !!s && (ActiveRenewalStatuses as readonly string[]).includes(s);

/** A renewal quotation can be (re)created while the case is active and no quotation is still in play. */
export function canCreateQuotation(c: Pick<RenewalCase, 'status' | 'quotationId' | 'quotationStatus'>): boolean {
  if (!isActiveCase(c.status)) return false;
  return !c.quotationId || ['DECLINED', 'EXPIRED', 'REJECTED'].includes(c.quotationStatus ?? '');
}

export type DayListError = 'required' | 'invalid' | 'range' | 'duplicate' | 'tooMany';

/**
 * Parses a comma / space separated list of reminder days ("90, 60, 30, 7, 0") with the backend's rules
 * (RenewalReminderPolicy.Normalize): before = 1..12 entries within 0..365; after = 0..12 entries within 1..365; unique.
 */
export function parseDayList(text: string, kind: 'before' | 'after'): { values: number[]; error?: DayListError } {
  const parts = text.split(/[\s,;]+/).map((p) => p.trim()).filter(Boolean);
  if (parts.length === 0) return kind === 'before' ? { values: [], error: 'required' } : { values: [] };
  if (parts.some((p) => !/^\d+$/.test(p))) return { values: [], error: 'invalid' };
  const values = parts.map(Number);
  if (values.length > 12) return { values, error: 'tooMany' };
  const min = kind === 'before' ? 0 : 1;
  if (values.some((v) => v < min || v > 365)) return { values, error: 'range' };
  if (new Set(values).size !== values.length) return { values, error: 'duplicate' };
  return { values: kind === 'before' ? [...values].sort((a, b) => b - a) : [...values].sort((a, b) => a - b) };
}

export interface TermForm {
  termType: TermType; name: string; productId: number | null; startDate: string; endDate: string; renewalPrice: number | null; vatPercent: string; billingCycle: string; notes: string;
}

export const emptyTermForm = (): TermForm => ({ termType: 'HOSTING', name: '', productId: null, startDate: '', endDate: '', renewalPrice: null, vatPercent: '10', billingCycle: 'ANNUAL', notes: '' });

export type TermFormErrors = Partial<Record<keyof TermForm, 'required' | 'dateOrder' | 'range'>>;

export function validateTermForm(f: TermForm): TermFormErrors {
  const e: TermFormErrors = {};
  if (!f.name.trim()) e.name = 'required';
  if (!f.startDate) e.startDate = 'required';
  if (!f.endDate) e.endDate = 'required';
  else if (f.startDate && f.endDate < f.startDate) e.endDate = 'dateOrder';
  const vat = Number(f.vatPercent);
  if (f.vatPercent === '' || Number.isNaN(vat) || vat < 0 || vat > 100) e.vatPercent = 'range';
  if (f.termType !== 'WARRANTY' && !f.billingCycle) e.billingCycle = 'required';
  if (f.renewalPrice !== null && f.renewalPrice < 0) e.renewalPrice = 'range';
  return e;
}

export function termPayload(f: TermForm, contractId?: number, rowVersion?: string | null) {
  return {
    ...(contractId ? { contractId } : {}), termType: f.termType, name: f.name.trim(), productId: f.productId, startDate: f.startDate, endDate: f.endDate,
    renewalPrice: f.renewalPrice, vatPercent: Number(f.vatPercent), billingCycle: f.termType === 'WARRANTY' ? (f.billingCycle || null) : f.billingCycle,
    notes: f.notes.trim() || null, ...(rowVersion ? { rowVersion } : {}),
  };
}
