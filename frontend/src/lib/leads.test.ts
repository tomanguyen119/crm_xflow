import { describe, expect, it } from 'vitest';
import { canConvertLead, nextLeadStatuses } from './leads';

describe('lead rules', () => {
  it('only offers convert for convertible statuses', () => {
    expect(canConvertLead('QUALIFIED')).toBe(true);
    expect(canConvertLead('NEW')).toBe(true);
    expect(canConvertLead('CONVERTED')).toBe(false);
    expect(canConvertLead('DUPLICATE')).toBe(false);
    expect(canConvertLead('UNQUALIFIED')).toBe(false);
    expect(canConvertLead(undefined)).toBe(false);
  });
  it('mirrors the backend status transitions', () => {
    expect(nextLeadStatuses('QUALIFIED')).toEqual(['NURTURING', 'UNQUALIFIED']);
    expect(nextLeadStatuses('CONVERTED')).toEqual([]);
    expect(nextLeadStatuses('X')).toEqual([]);
  });
});
