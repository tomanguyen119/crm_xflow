import { describe, expect, it } from 'vitest';
import type { SegmentMeta } from '@/types/marketing';
import { changeField, changeOp, newRule, normalizeRule, rulesForEntity, splitList, validateRule, valueInput } from './segments';

// Same shape as GET marketing/segments/meta (subset of the backend catalog).
const meta: SegmentMeta = {
  entityTypes: ['LEAD', 'CONTACT', 'CUSTOMER'],
  matches: ['ALL', 'ANY'],
  exclusionReasons: ['NO_ADDRESS', 'NO_CONSENT', 'UNSUBSCRIBED', 'DUPLICATE'],
  limits: { maxRules: 30, maxListItems: 3, maxTextLength: 10 },
  fields: [
    { field: 'productLine', label: 'Dòng sản phẩm', kind: 'EnumList', ops: ['in', 'not_in'], entities: ['LEAD', 'CONTACT', 'CUSTOMER'], options: ['XFLOW', 'HRONLINE'] },
    { field: 'industry', label: 'Ngành', kind: 'TextList', ops: ['in', 'not_in', 'contains'], entities: ['LEAD', 'CONTACT', 'CUSTOMER'] },
    { field: 'leadScore', label: 'Điểm', kind: 'Integer', ops: ['gte', 'lte', 'between'], entities: ['LEAD'], min: 0, max: 100 },
    { field: 'lastActivity', label: 'Hoạt động', kind: 'Date', ops: ['before', 'after', 'within_days', 'not_within_days'], entities: ['LEAD', 'CONTACT', 'CUSTOMER'], min: 1, max: 3650 },
    { field: 'consentChannel', label: 'Kênh', kind: 'Channel', ops: ['eq'], entities: ['LEAD', 'CONTACT', 'CUSTOMER'], options: ['EMAIL', 'SMS', 'ZALO'] },
    { field: 'tags', label: 'Thẻ', kind: 'TagList', ops: ['any_of', 'all_of', 'none_of'], entities: ['LEAD', 'CONTACT', 'CUSTOMER'] },
  ],
};

describe('segment rule editor', () => {
  it('creates a rule from the first applicable field and operator', () => {
    expect(newRule(meta, 'LEAD')).toEqual({ field: 'productLine', op: 'in', value: [] });
  });

  it('picks the value input from kind and operator', () => {
    const f = (n: string) => meta.fields.find((x) => x.field === n)!;
    expect(valueInput(f('industry'), 'in')).toBe('multiText');
    expect(valueInput(f('industry'), 'contains')).toBe('text');
    expect(valueInput(f('leadScore'), 'between')).toBe('range');
    expect(valueInput(f('leadScore'), 'gte')).toBe('number');
    expect(valueInput(f('lastActivity'), 'before')).toBe('date');
    expect(valueInput(f('lastActivity'), 'within_days')).toBe('days');
    expect(valueInput(f('consentChannel'), 'eq')).toBe('option');
  });

  it('resets the value when field or input kind changes, keeps it otherwise', () => {
    const r = { field: 'industry', op: 'in', value: ['IT'] };
    expect(changeOp(meta, r, 'not_in').value).toEqual(['IT']);
    expect(changeOp(meta, r, 'contains').value).toBe('');
    expect(changeField(meta, r, 'leadScore')).toEqual({ field: 'leadScore', op: 'gte', value: null });
    expect(changeOp(meta, { field: 'leadScore', op: 'gte', value: 50 }, 'between').value).toEqual([0, 100]);
    expect(changeField(meta, r, 'consentChannel').value).toBe('EMAIL');
  });

  it('drops rules that do not apply to a new entity type', () => {
    const res = rulesForEntity(meta, [{ field: 'leadScore', op: 'gte', value: 1 }, { field: 'tags', op: 'any_of', value: ['vip'] }], 'CONTACT');
    expect(res.removed).toBe(1);
    expect(res.rules.map((r) => r.field)).toEqual(['tags']);
  });

  it('validates values against the catalog limits', () => {
    const v = (field: string, op: string, value: unknown, entity = 'LEAD') => validateRule(meta, { field, op, value }, entity)?.key ?? null;
    expect(v('productLine', 'in', [])).toBe('required');
    expect(v('productLine', 'in', ['XFLOW'])).toBeNull();
    expect(v('productLine', 'in', ['NOPE'])).toBe('invalidItem');
    expect(v('industry', 'in', ['a', 'b', 'c', 'd'])).toBe('tooMany');
    expect(v('industry', 'contains', 'x'.repeat(11))).toBe('tooLong');
    expect(v('leadScore', 'gte', 101)).toBe('range');
    expect(v('leadScore', 'gte', 2.5)).toBe('range');
    expect(v('leadScore', 'between', [60, 40])).toBe('rangeOrder');
    expect(v('leadScore', 'between', [40, 60])).toBeNull();
    expect(v('leadScore', 'gte', 10, 'CUSTOMER')).toBe('notForEntity');
    expect(v('lastActivity', 'before', '2026-13-45')).toBe('date');
    expect(v('lastActivity', 'after', '2026-01-31')).toBeNull();
    expect(v('lastActivity', 'within_days', 0)).toBe('range');
    expect(v('consentChannel', 'eq', 'SMS')).toBeNull();
    expect(v('nope', 'in', [])).toBe('unknownField');
    expect(v('tags', 'in', ['x'])).toBe('unknownOp');
  });

  it('normalises list values and splits typed text', () => {
    expect(normalizeRule({ field: 'tags', op: 'any_of', value: [' VIP ', 'vip', '', 'b2b'] }).value).toEqual(['VIP', 'b2b']);
    expect(splitList('a, b;c\n d ,')).toEqual(['a', 'b', 'c', 'd']);
  });
});
