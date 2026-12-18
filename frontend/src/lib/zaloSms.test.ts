import { describe, expect, it } from 'vitest';
import { budgetTone, isVnMobile, mappingBody, parseNumberList, tokenState, unmappedRequired, type ZnsParam } from './zaloSms';

const p = (name: string, require = true, acceptNull = false): ZnsParam => ({ name, require, acceptNull, type: 'STRING', maxLength: 30 });

describe('zaloSms helpers', () => {
  it('classifies token expiry', () => {
    const now = new Date('2026-12-18T00:00:00Z');
    expect(tokenState(null, now)).toBe('none');
    expect(tokenState('2026-12-17T23:59:00Z', now)).toBe('expired');
    expect(tokenState('2026-12-18T01:00:00Z', now)).toBe('expiring');
    expect(tokenState('2026-12-18T05:00:00Z', now)).toBe('ok');
  });

  it('parses reminder lead-time lists', () => {
    expect(parseNumberList('2, 24', 1, 168)).toEqual([24, 2]);
    expect(parseNumberList('3;0;3', 0, 60)).toEqual([3, 0]);
    expect(parseNumberList('', 0, 60)).toEqual([]);
    expect(parseNumberList('0', 1, 168)).toBeNull();
    expect(parseNumberList('1.5', 1, 168)).toBeNull();
    expect(parseNumberList('1,2,3,4,5,6', 1, 168)).toBeNull();
  });

  it('finds unmapped required ZNS params and builds the mapping body', () => {
    const params = [p('customer_name'), p('order_code'), p('note', false), p('optional', true, true)];
    expect(unmappedRequired(params, { customer_name: '{{contactName}}', order_code: '  ' })).toEqual(['order_code']);
    expect(mappingBody(params, { customer_name: ' {{contactName}} ', note: '', unknown: 'x' })).toEqual({ customer_name: '{{contactName}}' });
  });

  it('picks the budget gauge colour', () => {
    expect(budgetTone(null)).toBe('neutral');
    expect(budgetTone(50, 80)).toBe('success');
    expect(budgetTone(80, 80)).toBe('warning');
    expect(budgetTone(120, 80)).toBe('danger');
  });

  it('checks Vietnamese mobile numbers', () => {
    expect(isVnMobile('0905 111 222')).toBe(true);
    expect(isVnMobile('+84905111222')).toBe(true);
    expect(isVnMobile('0241234567')).toBe(false);
    expect(isVnMobile('12345')).toBe(false);
  });
});
