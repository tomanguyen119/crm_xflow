import { describe, expect, it } from 'vitest';
import { ApiError } from './api';
import {
  canApproveRefund, canRefund, contractRefundsLink, formatMoneyInput, isOwnRefund, isRefundExceedsError, parseMoneyInput, pendingRefundAmount,
  refundableAmount, refundBody, refundedAmount, refundFilters, validateRefund, type RefundForm,
} from './refunds';

const pending = { status: 'PENDING_APPROVAL', amount: 2_000_000 };
const confirmed = { status: 'CONFIRMED', amount: 1_000_000 };
const rejected = { status: 'REJECTED', amount: 5_000_000 };
const refunds = [pending, confirmed, rejected].map((r, i) => ({ id: i + 1, paymentId: 9, contractId: 3, reason: 'x', method: 'CASH', refundedAt: '2026-12-01', ...r }));

describe('refund amounts', () => {
  it('reserves pending refunds and ignores rejected ones', () => {
    expect(pendingRefundAmount(refunds)).toBe(2_000_000);
    expect(pendingRefundAmount(null)).toBe(0);
    expect(refundableAmount({ amount: 10_000_000, refundedAmount: 1_000_000, refunds })).toBe(7_000_000);
  });
  it('uses refundedAmount from the API, else the confirmed refunds', () => {
    expect(refundedAmount({ refundedAmount: 3, refunds })).toBe(3);
    expect(refundedAmount({ refunds })).toBe(1_000_000);
    expect(refundableAmount({ amount: 10_000_000, refunds })).toBe(7_000_000);
  });
  it('never goes below zero', () => {
    expect(refundableAmount({ amount: 1_000_000, refundedAmount: 1_000_000, refunds: [pending] })).toBe(0);
  });
});

describe('canRefund', () => {
  it('only CONFIRMED payments with something left', () => {
    expect(canRefund({ status: 'CONFIRMED', amount: 5, refundedAmount: 0 })).toBe(true);
    expect(canRefund({ status: 'CONFIRMED', amount: 5, refundedAmount: 5 })).toBe(false);
    expect(canRefund({ status: 'REFUNDED', amount: 5, refundedAmount: 5 })).toBe(false);
    expect(canRefund({ status: 'PENDING_CONFIRMATION', amount: 5 })).toBe(false);
    expect(canRefund({ status: 'CONFIRMED', amount: 2_000_000, refundedAmount: 0, refunds: [pending] })).toBe(false);
  });
});

describe('canApproveRefund', () => {
  it('refuses the requester and decided refunds', () => {
    expect(canApproveRefund({ status: 'PENDING_APPROVAL', requestedBy: 7 }, 7)).toBe(false);
    expect(canApproveRefund({ status: 'PENDING_APPROVAL', requestedBy: 7 }, 8)).toBe(true);
    expect(canApproveRefund({ status: 'CONFIRMED', requestedBy: 7 }, 8)).toBe(false);
    expect(canApproveRefund({ status: 'PENDING_APPROVAL', requestedBy: 7 }, null)).toBe(false);
    expect(isOwnRefund({ requestedBy: 7 }, 7)).toBe(true);
    expect(isOwnRefund({ requestedBy: 7 }, undefined)).toBe(false);
  });
});

describe('money input', () => {
  it('parses digits only and formats with vi-VN grouping', () => {
    expect(parseMoneyInput('1.250.000 ₫')).toBe(1_250_000);
    expect(parseMoneyInput('abc')).toBeNull();
    expect(parseMoneyInput('')).toBeNull();
    expect(parseMoneyInput('99999999999999999999')).toBeNull();
    expect(formatMoneyInput(1_250_000)).toBe('1.250.000');
    expect(formatMoneyInput(null)).toBe('');
  });
});

describe('validateRefund', () => {
  const ok: RefundForm = { amount: 500_000, method: 'BANK_TRANSFER', refundedAt: '2026-12-18', reference: '', reason: 'Khách hủy hạng mục' };
  it('accepts a valid request', () => {
    expect(validateRefund(ok, 500_000)).toEqual({});
  });
  it('checks amount, max, date, reason and reference', () => {
    expect(validateRefund({ ...ok, amount: null }, 1).amount).toBe('refunds.amountRequired');
    expect(validateRefund({ ...ok, amount: 0 }, 1).amount).toBe('refunds.amountRequired');
    expect(validateRefund(ok, 499_999).amount).toBe('refunds.amountExceeds');
    expect(validateRefund({ ...ok, refundedAt: '' }, 1e9).refundedAt).toBe('refunds.dateRequired');
    expect(validateRefund({ ...ok, reason: '  ' }, 1e9).reason).toBe('refunds.reasonRequired');
    expect(validateRefund({ ...ok, reason: 'x'.repeat(1001) }, 1e9).reason).toBe('refunds.reasonTooLong');
    expect(validateRefund({ ...ok, reference: 'x'.repeat(101) }, 1e9).reference).toBe('refunds.referenceTooLong');
  });
  it('builds the request body', () => {
    expect(refundBody({ ...ok, reason: ' r ', reference: ' ' })).toEqual({ amount: 500_000, reason: 'r', method: 'BANK_TRANSFER', refundedAt: '2026-12-18', reference: null });
    expect(refundBody({ ...ok, reference: 'UNC-1' }).reference).toBe('UNC-1');
  });
  it('recognises refund_exceeds_payment', () => {
    expect(isRefundExceedsError(new ApiError(422, { title: 'x', code: 'refund_exceeds_payment' } as never))).toBe(true);
    expect(isRefundExceedsError(new ApiError(422, { title: 'x', code: 'other' } as never))).toBe(false);
  });
});

describe('refundFilters', () => {
  it('defaults to the approval queue; ALL means every status', () => {
    expect(refundFilters(new URLSearchParams(''))).toEqual({ status: 'PENDING_APPROVAL', contractId: null });
    expect(refundFilters(new URLSearchParams('status=ALL&contractId=12'))).toEqual({ status: '', contractId: 12 });
    expect(refundFilters(new URLSearchParams('status=REJECTED&contractId=abc'))).toEqual({ status: 'REJECTED', contractId: null });
    expect(refundFilters(new URLSearchParams(contractRefundsLink(5).split('?')[1]))).toEqual({ status: '', contractId: 5 });
  });
});
