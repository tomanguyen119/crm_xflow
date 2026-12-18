import type { SegmentFieldMeta, SegmentMeta, SegmentRule } from '@/types/marketing';

/**
 * Pure logic of the segment rule editor. Fields, operators, options and ranges come only from
 * GET marketing/segments/meta; this module decides which input to show and what value shape to send
 * (the shapes the backend SegmentRuleCompiler parses).
 */
export type ValueInput = 'multiOption' | 'multiText' | 'text' | 'number' | 'range' | 'date' | 'days' | 'option';

export function valueInput(field: SegmentFieldMeta, op: string): ValueInput {
  switch (field.kind) {
    case 'EnumList': return 'multiOption';
    case 'TagList': return 'multiText';
    case 'TextList': return op === 'contains' ? 'text' : 'multiText';
    case 'Text': return 'text';
    case 'Integer': return op === 'between' ? 'range' : 'number';
    case 'Days': return 'days';
    case 'Date': return op === 'before' || op === 'after' ? 'date' : 'days';
    case 'Channel': return field.options?.length ? 'option' : 'text';
    default: return 'text';
  }
}

export function defaultValue(field: SegmentFieldMeta, op: string): unknown {
  switch (valueInput(field, op)) {
    case 'multiOption':
    case 'multiText': return [];
    case 'range': return [field.min ?? 0, field.max ?? 100];
    case 'number':
    case 'days': return null;
    case 'option': return field.options?.[0] ?? '';
    default: return '';
  }
}

export function fieldsFor(meta: SegmentMeta, entityType: string): SegmentFieldMeta[] {
  return meta.fields.filter((f) => f.entities.includes(entityType));
}

export function findField(meta: SegmentMeta, name: string): SegmentFieldMeta | undefined {
  return meta.fields.find((f) => f.field === name);
}

export function newRule(meta: SegmentMeta, entityType: string): SegmentRule | null {
  const f = fieldsFor(meta, entityType)[0];
  if (!f) return null;
  return { field: f.field, op: f.ops[0], value: defaultValue(f, f.ops[0]) };
}

/** Switch a rule to another field: first operator of that field and an empty value. */
export function changeField(meta: SegmentMeta, rule: SegmentRule, fieldName: string): SegmentRule {
  const f = findField(meta, fieldName);
  if (!f) return rule;
  return { field: f.field, op: f.ops[0], value: defaultValue(f, f.ops[0]) };
}

/** Switch operator; the value is kept when the input kind does not change (e.g. in ↔ not_in). */
export function changeOp(meta: SegmentMeta, rule: SegmentRule, op: string): SegmentRule {
  const f = findField(meta, rule.field);
  if (!f) return { ...rule, op };
  const same = valueInput(f, rule.op) === valueInput(f, op);
  return { field: rule.field, op, value: same ? rule.value : defaultValue(f, op) };
}

/** Rules whose field does not apply to `entityType` are dropped when the entity type changes. */
export function rulesForEntity(meta: SegmentMeta, rules: SegmentRule[], entityType: string): { rules: SegmentRule[]; removed: number } {
  const kept = rules.filter((r) => findField(meta, r.field)?.entities.includes(entityType));
  return { rules: kept, removed: rules.length - kept.length };
}

const isInt = (v: unknown): v is number => typeof v === 'number' && Number.isInteger(v);

/** Returns an i18n key under `marketing.ruleErrors.*` (with params) or null when the rule is valid. */
export function validateRule(meta: SegmentMeta, rule: SegmentRule, entityType: string): { key: string; params?: Record<string, unknown> } | null {
  const f = findField(meta, rule.field);
  if (!f) return { key: 'unknownField' };
  if (!f.entities.includes(entityType)) return { key: 'notForEntity' };
  if (!f.ops.includes(rule.op)) return { key: 'unknownOp' };
  const maxItems = meta.limits?.maxListItems ?? 200;
  const maxText = meta.limits?.maxTextLength ?? 200;
  const min = f.min ?? undefined;
  const max = f.max ?? undefined;
  const inRange = (n: number) => (min === undefined || n >= min) && (max === undefined || n <= max);
  const v = rule.value;
  switch (valueInput(f, rule.op)) {
    case 'multiOption':
    case 'multiText': {
      if (!Array.isArray(v) || v.length === 0) return { key: 'required' };
      if (v.length > maxItems) return { key: 'tooMany', params: { max: maxItems } };
      if (v.some((x) => typeof x !== 'string' || !x.trim() || x.length > maxText)) return { key: 'invalidItem' };
      if (f.options?.length && v.some((x) => !f.options!.includes(x as string))) return { key: 'invalidItem' };
      return null;
    }
    case 'text':
    case 'option':
      if (typeof v !== 'string' || !v.trim()) return { key: 'required' };
      if (v.length > maxText) return { key: 'tooLong', params: { max: maxText } };
      if (f.options?.length && !f.options.includes(v)) return { key: 'invalidItem' };
      return null;
    case 'number':
    case 'days':
      if (v === null || v === undefined || v === '') return { key: 'required' };
      if (!isInt(v) || !inRange(v)) return { key: 'range', params: { min: min ?? '', max: max ?? '' } };
      return null;
    case 'range': {
      if (!Array.isArray(v) || v.length !== 2 || !isInt(v[0]) || !isInt(v[1])) return { key: 'required' };
      if (!inRange(v[0]) || !inRange(v[1])) return { key: 'range', params: { min: min ?? '', max: max ?? '' } };
      if (v[0] > v[1]) return { key: 'rangeOrder' };
      return null;
    }
    case 'date':
      if (typeof v !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(v) || Number.isNaN(Date.parse(v))) return { key: 'date' };
      return null;
  }
  return null;
}

export function validateRules(meta: SegmentMeta, rules: SegmentRule[], entityType: string): (ReturnType<typeof validateRule>)[] {
  return rules.map((r) => validateRule(meta, r, entityType));
}

/** Clean values before sending: trims text, drops duplicates and blank list items. */
export function normalizeRule(rule: SegmentRule): SegmentRule {
  const v = rule.value;
  if (Array.isArray(v) && v.every((x) => typeof x === 'string')) {
    const seen = new Set<string>();
    const out: string[] = [];
    for (const x of v as string[]) {
      const s = x.trim();
      if (s && !seen.has(s.toLowerCase())) { seen.add(s.toLowerCase()); out.push(s); }
    }
    return { ...rule, value: out };
  }
  if (typeof v === 'string') return { ...rule, value: v.trim() };
  return rule;
}

/** Splits free text typed into a list input ("a, b; c" or one per line). */
export function splitList(text: string): string[] {
  return text.split(/[,;\n]/).map((s) => s.trim()).filter(Boolean);
}
