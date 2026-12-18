import { describe, expect, it } from 'vitest';
import {
  conflictingFields, cumulativeOffsets, emptySequence, fillableFields, moveItem, offsetLabel, rate, sequenceBody, skipReasonKey, splitList, toggleDay,
  validateRule, validateSequence, emptyRule,
} from './nurture';

describe('nurture helpers', () => {
  it('computes step offsets and labels', () => {
    const offsets = cumulativeOffsets([{ delayDays: 0, delayHours: 0 }, { delayDays: 2, delayHours: 0 }, { delayDays: 1, delayHours: 6 }]);
    expect(offsets).toEqual([0, 48, 78]);
    expect(offsets.map(offsetLabel)).toEqual(['D+0', 'D+2', 'D+3 6h']);
  });

  it('toggles send days Monday-first', () => {
    expect(toggleDay('1111100', 5)).toBe('1111110');
    expect(toggleDay('1111100', 0)).toBe('0111100');
    expect(toggleDay('bad', 6)).toBe('1111101');
  });

  it('validates a sequence like the backend', () => {
    const f = emptySequence();
    expect(validateSequence(f).map((i) => i.path)).toEqual(['name']);
    const bad = { ...f, name: 'Chuỗi', sendWindowStartHour: 18, sendWindowEndHour: 6, sendDays: '0000000', autoMinScore: 80, autoMaxScore: 20,
      steps: [{ name: '', channel: 'EMAIL', templateId: null, delayDays: 400, delayHours: 24 }] };
    expect(validateSequence(bad).map((i) => i.path)).toEqual(['sendWindow', 'sendDays', 'autoScore', 'steps.0.templateId', 'steps.0.delayDays', 'steps.0.delayHours']);
    const ok = { ...f, name: 'Chuỗi', steps: [{ name: 'B1', channel: 'SMS', templateId: 3, delayDays: 0, delayHours: 0 }] };
    expect(validateSequence(ok)).toEqual([]);
  });

  it('builds the request body with trimmed values and step ids', () => {
    const body = sequenceBody({ ...emptySequence(), name: '  Chuỗi A ', description: '  ', steps: [{ id: 5, name: ' Giới thiệu ', channel: 'EMAIL', templateId: 2, delayDays: 1, delayHours: 2, templateName: 'x' }] }, 'AAA=');
    expect(body.name).toBe('Chuỗi A');
    expect(body.description).toBeNull();
    expect(body.steps).toEqual([{ id: 5, name: 'Giới thiệu', channel: 'EMAIL', templateId: 2, delayDays: 1, delayHours: 2 }]);
    expect(body.rowVersion).toBe('AAA=');
  });

  it('moves items, computes rates and splits lists', () => {
    expect(moveItem([1, 2, 3], 2, 0)).toEqual([3, 1, 2]);
    expect(moveItem([1, 2, 3], 0, -1)).toEqual([1, 2, 3]);
    expect(rate(1, 4)).toBe(0.25);
    expect(rate(1, 0)).toBeNull();
    expect(splitList('Hà Nội, hà nội; Đà Nẵng\nHồ Chí Minh,')).toEqual(['Hà Nội', 'Đà Nẵng', 'Hồ Chí Minh']);
  });

  it('finds conflicting and fillable merge fields', () => {
    const target = { fullName: 'Nguyễn An', phone: '0901234567', email: null, companyName: 'ACME' };
    const source = { fullName: 'nguyễn an', phone: '0912345678', email: 'an@acme.vn', companyName: '' };
    expect(conflictingFields(target, source)).toEqual(['phone']);
    expect(fillableFields(target, source)).toEqual(['email']);
  });

  it('validates assignment rules and maps skip reasons', () => {
    expect(validateRule(emptyRule()).map((i) => i.path)).toEqual(['name', 'memberUserIds']);
    expect(validateRule({ ...emptyRule(), name: 'R', priority: -1, memberUserIds: [1] }).map((i) => i.path)).toEqual(['priority']);
    expect(skipReasonKey('LEAD_STATUS_CONVERTED')).toEqual({ key: 'LEAD_STATUS', status: 'CONVERTED' });
    expect(skipReasonKey('ALREADY_ENROLLED')).toEqual({ key: 'ALREADY_ENROLLED' });
  });
});
