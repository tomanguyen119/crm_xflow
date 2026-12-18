import { describe, expect, it } from 'vitest';
import { crEditState, crStatusOptions } from './changeRequests';

const base = { status: 'DRAFT', isBillable: true, quotationId: null };
const edit = (p: Partial<{ status: string; isBillable: boolean; quotationId: number | null; reason: string }> = {}) => ({ status: 'DRAFT', isBillable: true, quotationId: null, reason: '', ...p });

describe('change request workflow', () => {
  it('offers only allowed transitions, APPROVED only to approvers', () => {
    expect(crStatusOptions('DRAFT', true)).toEqual(['DRAFT', 'ESTIMATED', 'QUOTED', 'APPROVED', 'REJECTED', 'CANCELLED']);
    expect(crStatusOptions('DRAFT', false)).not.toContain('APPROVED');
    expect(crStatusOptions('APPROVED', true)).toEqual(['APPROVED', 'IN_PROGRESS', 'CANCELLED']);
    expect(crStatusOptions('DONE', true)).toEqual(['DONE']);
  });

  it('requires a reason to reject or cancel', () => {
    const s = crEditState(base, edit({ status: 'REJECTED' }), true);
    expect(s.reasonRequired).toBe(true);
    expect(s.errors.reason).toBe('changeRequests.reasonRequired');
    expect(crEditState(base, edit({ status: 'CANCELLED', reason: 'Khách hủy' }), true).errors).toEqual({});
    expect(crEditState(base, edit({ status: 'ESTIMATED' }), false).reasonRequired).toBe(false);
  });

  it('billable to free needs the approve permission and a reason, only before quoting', () => {
    expect(crEditState(base, edit({ isBillable: false }), false).errors.isBillable).toBe('changeRequests.freeForbidden');
    expect(crEditState(base, edit({ isBillable: false }), false).billingEditable).toBe(false);
    const ok = crEditState(base, edit({ isBillable: false }), true);
    expect(ok.reasonRequired).toBe(true);
    expect(ok.errors).toEqual({ reason: 'changeRequests.reasonRequired' });
    const quoted = { status: 'QUOTED', isBillable: true, quotationId: 5 };
    expect(crEditState(quoted, edit({ status: 'QUOTED', quotationId: 5, isBillable: false, reason: 'x' }), true).errors.isBillable).toBe('changeRequests.billingLocked');
    // free → billable needs no approval
    expect(crEditState({ ...base, isBillable: false }, edit({ isBillable: true }), false).errors).toEqual({});
  });

  it('freezes billing and quotation once approved', () => {
    const approved = { status: 'APPROVED', isBillable: true, quotationId: 5 };
    const s = crEditState(approved, edit({ status: 'APPROVED', quotationId: 6 }), true);
    expect(s.quotationEditable).toBe(false);
    expect(s.billingEditable).toBe(false);
    expect(s.errors.quotationId).toBe('changeRequests.committedLocked');
  });

  it('checks QUOTED needs a quotation, invalid jumps and closed requests', () => {
    expect(crEditState(base, edit({ status: 'QUOTED' }), true).errors.quotationId).toBe('changeRequests.quotedNeedsQuotation');
    expect(crEditState(base, edit({ status: 'DONE' }), true).errors.status).toBe('changeRequests.invalidTransition');
    expect(crEditState(base, edit({ status: 'APPROVED' }), false).errors.status).toBe('changeRequests.approveForbidden');
    expect(crEditState({ status: 'DONE', isBillable: true }, edit({ status: 'DONE' }), true).closed).toBe(true);
  });
});
