import { describe, expect, it } from 'vitest';
import { canCreateQuotation, daysTone, emptyTermForm, isActiveCase, parseDayList, termPayload, validateTermForm } from './renewals';

describe('parseDayList', () => {
  it('parses and sorts days before descending, after ascending', () => {
    expect(parseDayList('7, 90 30;0 60', 'before')).toEqual({ values: [90, 60, 30, 7, 0] });
    expect(parseDayList('30 7', 'after')).toEqual({ values: [7, 30] });
  });
  it('requires at least one day before but allows an empty after list', () => {
    expect(parseDayList('  ', 'before').error).toBe('required');
    expect(parseDayList('', 'after')).toEqual({ values: [] });
  });
  it('rejects invalid, out of range, duplicated and too many entries', () => {
    expect(parseDayList('30, abc', 'before').error).toBe('invalid');
    expect(parseDayList('-1', 'before').error).toBe('invalid');
    expect(parseDayList('366', 'before').error).toBe('range');
    expect(parseDayList('0', 'after').error).toBe('range');
    expect(parseDayList('30, 30', 'before').error).toBe('duplicate');
    expect(parseDayList(Array.from({ length: 13 }, (_, i) => i).join(','), 'before').error).toBe('tooMany');
  });
});

describe('case helpers', () => {
  it('colours the remaining days by urgency', () => {
    expect(daysTone(-1)).toBe('danger');
    expect(daysTone(0)).toBe('warning');
    expect(daysTone(30)).toBe('info');
    expect(daysTone(31)).toBe('neutral');
  });
  it('only active cases without a live quotation can get a new quotation', () => {
    expect(isActiveCase('QUOTED')).toBe(true);
    expect(isActiveCase('WON')).toBe(false);
    expect(canCreateQuotation({ status: 'OPEN', quotationId: null, quotationStatus: null })).toBe(true);
    expect(canCreateQuotation({ status: 'QUOTED', quotationId: 5, quotationStatus: 'SENT' })).toBe(false);
    expect(canCreateQuotation({ status: 'QUOTED', quotationId: 5, quotationStatus: 'DECLINED' })).toBe(true);
    expect(canCreateQuotation({ status: 'LOST', quotationId: null, quotationStatus: null })).toBe(false);
  });
});

describe('term form', () => {
  it('validates required fields, date order and VAT range', () => {
    const f = { ...emptyTermForm(), vatPercent: '101' };
    expect(validateTermForm(f)).toEqual({ name: 'required', startDate: 'required', endDate: 'required', vatPercent: 'range' });
    expect(validateTermForm({ ...emptyTermForm(), name: 'Hosting', startDate: '2026-02-01', endDate: '2026-01-01' }).endDate).toBe('dateOrder');
    expect(validateTermForm({ ...emptyTermForm(), name: 'Hosting', startDate: '2026-01-01', endDate: '2026-12-31' })).toEqual({});
  });
  it('builds the API payload', () => {
    const p = termPayload({ ...emptyTermForm(), name: ' Hosting ', startDate: '2026-01-01', endDate: '2026-12-31', renewalPrice: 12_000_000, notes: ' ' }, 3, 'AA');
    expect(p).toEqual({ contractId: 3, termType: 'HOSTING', name: 'Hosting', productId: null, startDate: '2026-01-01', endDate: '2026-12-31', renewalPrice: 12_000_000, vatPercent: 10, billingCycle: 'ANNUAL', notes: null, rowVersion: 'AA' });
  });
});
