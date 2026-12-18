import { ApiError } from './api';
import type { Payment, Refund } from '@/types/models';

type RefundAmounts = { refunds?: readonly Pick<Refund, 'status' | 'amount'>[] | null; refundedAmount?: number | null };

/** Refunds still waiting for a decision reserve their amount (backend: amount − refunded − pending). */
export function pendingRefundAmount(refunds: readonly Pick<Refund, 'status' | 'amount'>[] | null | undefined): number {
  return (refunds ?? []).filter((r) => r.status === 'PENDING_APPROVAL').reduce((a, r) => a + (Number(r.amount) || 0), 0);
}

/** Confirmed refunds: the API's `refundedAmount`, or the sum of CONFIRMED `refunds[]` when the field is missing. */
export function refundedAmount(p: RefundAmounts): number {
  if (typeof p.refundedAmount === 'number') return p.refundedAmount;
  return (p.refunds ?? []).filter((r) => r.status === 'CONFIRMED').reduce((a, r) => a + (Number(r.amount) || 0), 0);
}

/**
 * Most that can still be refunded: amount − confirmed refunds − pending refunds (never below 0).
 * Pending refunds are only known on `GET payments/{id}`; list rows (without `refunds`) give an upper bound.
 */
export function refundableAmount(p: Pick<Payment, 'amount'> & RefundAmounts): number {
  return Math.max(0, (Number(p.amount) || 0) - refundedAmount(p) - pendingRefundAmount(p.refunds));
}

/** The Refund action: CONFIRMED payments (REFUNDED = fully refunded) with something left to refund. */
export function canRefund(p: Pick<Payment, 'status' | 'amount'> & RefundAmounts): boolean {
  return p.status === 'CONFIRMED' && refundableAmount(p) > 0;
}

/** Separation of duties (as for payments): whoever requested a refund cannot approve it. */
export function canApproveRefund(r: Pick<Refund, 'status' | 'requestedBy'>, userId: number | null | undefined): boolean {
  return r.status === 'PENDING_APPROVAL' && !!userId && r.requestedBy !== userId;
}

export const isOwnRefund = (r: Pick<Refund, 'requestedBy'>, userId: number | null | undefined): boolean => !!userId && r.requestedBy === userId;

/** Digits of a money input ("1.250.000 ₫" → 1250000); null when there are none. VND has no decimals. */
export function parseMoneyInput(text: string): number | null {
  const digits = text.replace(/\D/g, '');
  if (!digits) return null;
  const n = Number(digits);
  return Number.isSafeInteger(n) ? n : null;
}

const grouped = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 });
/** Thousands-grouped display of a money input value (1250000 → "1.250.000"). */
export const formatMoneyInput = (value: number | null | undefined): string => (value === null || value === undefined ? '' : grouped.format(value));

export type RefundErrorKey = 'refunds.amountRequired' | 'refunds.amountExceeds' | 'refunds.reasonRequired' | 'refunds.reasonTooLong' | 'refunds.dateRequired' | 'refunds.referenceTooLong';

export interface RefundForm { amount: number | null; method: string; refundedAt: string; reference: string; reason: string }

/** Client-side mirror of the API checks; returns i18n keys per field. */
export function validateRefund(v: RefundForm, max: number): Partial<Record<keyof RefundForm, RefundErrorKey>> {
  const out: Partial<Record<keyof RefundForm, RefundErrorKey>> = {};
  if (v.amount === null || !(v.amount > 0)) out.amount = 'refunds.amountRequired';
  else if (v.amount > max) out.amount = 'refunds.amountExceeds';
  if (!/^\d{4}-\d{2}-\d{2}$/.test(v.refundedAt)) out.refundedAt = 'refunds.dateRequired';
  const reason = v.reason.trim();
  if (!reason) out.reason = 'refunds.reasonRequired';
  else if (reason.length > 1000) out.reason = 'refunds.reasonTooLong';
  if (v.reference.trim().length > 100) out.reference = 'refunds.referenceTooLong';
  return out;
}

/** Request body of `POST payments/{id}/refunds`. */
export function refundBody(v: RefundForm) {
  return { amount: v.amount, reason: v.reason.trim(), method: v.method, refundedAt: v.refundedAt, reference: v.reference.trim() || null };
}

export const isRefundExceedsError = (err: unknown): boolean => err instanceof ApiError && err.code === 'refund_exceeds_payment';

/** Status filter of the refunds page: `?status=` (ALL = every status), default PENDING_APPROVAL (the approval queue). */
export const REFUND_STATUS_ALL = 'ALL';
export function refundFilters(sp: URLSearchParams): { status: string; contractId: number | null } {
  const raw = sp.get('status');
  const status = raw === null ? 'PENDING_APPROVAL' : raw === REFUND_STATUS_ALL ? '' : raw;
  const cid = Number(sp.get('contractId'));
  return { status, contractId: Number.isInteger(cid) && cid > 0 ? cid : null };
}

/** Link to the refunds of one contract, every status (deployment-condition banner). */
export const contractRefundsLink = (contractId: number): string => `/payments/refunds?contractId=${contractId}&status=${REFUND_STATUS_ALL}`;
