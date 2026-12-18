import { useId, useState, type KeyboardEvent } from 'react';
import { Plus, Trash2, X } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { enumLabel, tx, type EnumGroup } from '@/lib/i18n-helpers';
import { changeField, changeOp, fieldsFor, findField, newRule, splitList, validateRule, valueInput } from '@/lib/segments';
import type { SegmentFieldMeta, SegmentMeta, SegmentRule } from '@/types/marketing';
import { Button } from '@/components/ui/Button';
import { Input, Select } from '@/components/ui/form';

/** Option lists of some catalog fields are existing enums; others are shown as their code. */
const OPTION_GROUPS: Record<string, EnumGroup> = {
  productLine: 'productLine', leadStatus: 'leadStatus', leadGrade: 'grade', sourceChannel: 'sourceChannel', customerStatus: 'customerStatus', consentChannel: 'channel',
};
export const fieldLabel = (f: SegmentFieldMeta) => tx(`enums.segmentField.${f.field}`, { defaultValue: f.label });
export const optionLabel = (field: string, code: string) => (OPTION_GROUPS[field] ? enumLabel(OPTION_GROUPS[field], code) : code);

/** Chip list input: Enter / comma adds, pasted lists are split. */
export function ChipsInput({ value, onChange, suggestions, disabled, invalid }: { value: string[]; onChange: (v: string[]) => void; suggestions?: string[]; disabled?: boolean; invalid?: boolean }) {
  const { t } = useTranslation();
  const [text, setText] = useState('');
  const listId = useId();
  const add = (raw: string) => {
    const items = splitList(raw).filter((x) => !value.some((v) => v.toLowerCase() === x.toLowerCase()));
    if (items.length) onChange([...value, ...items]);
    setText('');
  };
  const onKey = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); if (text.trim()) add(text); }
    else if (e.key === 'Backspace' && !text && value.length) onChange(value.slice(0, -1));
  };
  return (
    <div className={clsx('flex min-h-[38px] flex-wrap items-center gap-1 rounded-md border bg-white px-2 py-1', invalid ? 'border-red-400' : 'border-slate-300', disabled && 'bg-slate-50')}>
      {value.map((v) => (
        <span key={v} className="inline-flex items-center gap-1 rounded bg-brand-50 px-1.5 py-0.5 text-xs text-brand-800">
          {v}{!disabled && <button type="button" aria-label={t('common.delete')} onClick={() => onChange(value.filter((x) => x !== v))}><X className="h-3 w-3" /></button>}
        </span>
      ))}
      {!disabled && (
        <input className="min-w-[8rem] flex-1 border-0 p-0.5 text-sm outline-none focus:ring-0" value={text} list={suggestions?.length ? listId : undefined}
          placeholder={value.length ? '' : t('marketing.listPlaceholder')} onChange={(e) => setText(e.target.value)} onKeyDown={onKey}
          onBlur={() => text.trim() && add(text)} onPaste={(e) => { const s = e.clipboardData.getData('text'); if (/[,;\n]/.test(s)) { e.preventDefault(); add(s); } }} />
      )}
      {suggestions?.length ? <datalist id={listId}>{suggestions.map((s) => <option key={s} value={s} />)}</datalist> : null}
    </div>
  );
}

function ValueEditor({ field, rule, onChange, disabled, invalid, tagSuggestions }: {
  field: SegmentFieldMeta; rule: SegmentRule; onChange: (v: unknown) => void; disabled?: boolean; invalid?: boolean; tagSuggestions?: string[];
}) {
  const v = rule.value;
  const num = (s: string) => (s === '' ? null : Number(s));
  switch (valueInput(field, rule.op)) {
    case 'multiOption': {
      const sel = Array.isArray(v) ? (v as string[]) : [];
      return (
        <div className={clsx('flex flex-wrap gap-1 rounded-md p-0.5', invalid && 'ring-1 ring-red-400')}>
          {(field.options ?? []).map((o) => {
            const on = sel.includes(o);
            return (
              <button key={o} type="button" disabled={disabled} onClick={() => onChange(on ? sel.filter((x) => x !== o) : [...sel, o])}
                className={clsx('rounded-full border px-2 py-0.5 text-xs', on ? 'border-brand-600 bg-brand-600 text-white' : 'border-slate-300 bg-white text-slate-700 hover:border-brand-400')}>
                {optionLabel(field.field, o)}
              </button>
            );
          })}
        </div>
      );
    }
    case 'multiText':
      return <ChipsInput value={Array.isArray(v) ? (v as string[]) : []} onChange={onChange} disabled={disabled} invalid={invalid} suggestions={field.kind === 'TagList' ? tagSuggestions : undefined} />;
    case 'option':
      return (
        <Select value={String(v ?? '')} disabled={disabled} invalid={invalid} onChange={(e) => onChange(e.target.value)}>
          {(field.options ?? []).map((o) => <option key={o} value={o}>{optionLabel(field.field, o)}</option>)}
        </Select>
      );
    case 'number':
    case 'days':
      return <Input type="number" step={1} min={field.min ?? undefined} max={field.max ?? undefined} value={v === null || v === undefined ? '' : String(v)} disabled={disabled} invalid={invalid} onChange={(e) => onChange(num(e.target.value))} />;
    case 'range': {
      const r = Array.isArray(v) ? (v as (number | null)[]) : [null, null];
      return (
        <div className="flex items-center gap-1">
          <Input type="number" step={1} min={field.min ?? undefined} max={field.max ?? undefined} value={r[0] ?? ''} disabled={disabled} invalid={invalid} onChange={(e) => onChange([num(e.target.value), r[1]])} />
          <span className="text-slate-400">–</span>
          <Input type="number" step={1} min={field.min ?? undefined} max={field.max ?? undefined} value={r[1] ?? ''} disabled={disabled} invalid={invalid} onChange={(e) => onChange([r[0], num(e.target.value)])} />
        </div>
      );
    }
    case 'date':
      return <Input type="date" value={String(v ?? '')} disabled={disabled} invalid={invalid} onChange={(e) => onChange(e.target.value)} />;
    default:
      return <Input value={String(v ?? '')} disabled={disabled} invalid={invalid} onChange={(e) => onChange(e.target.value)} />;
  }
}

/** Rule rows driven entirely by the meta catalog. */
export function SegmentRuleEditor({ meta, entityType, rules, onChange, disabled, showErrors, tagSuggestions }: {
  meta: SegmentMeta; entityType: string; rules: SegmentRule[]; onChange: (rules: SegmentRule[]) => void; disabled?: boolean; showErrors?: boolean; tagSuggestions?: string[];
}) {
  const { t } = useTranslation();
  const fields = fieldsFor(meta, entityType);
  const set = (i: number, r: SegmentRule) => onChange(rules.map((x, j) => (j === i ? r : x)));
  const maxRules = meta.limits?.maxRules ?? 30;
  return (
    <div className="space-y-2" data-testid="segment-rules">
      {rules.length === 0 && <p className="rounded-md bg-slate-50 px-3 py-2 text-sm text-slate-500">{t('marketing.noRules')}</p>}
      {rules.map((r, i) => {
        const f = findField(meta, r.field);
        const err = validateRule(meta, r, entityType);
        return (
          <div key={i} className="grid grid-cols-1 gap-2 rounded-lg border border-slate-200 bg-white p-2 md:grid-cols-[minmax(10rem,14rem)_minmax(8rem,12rem)_1fr_auto]" data-testid="segment-rule">
            <Select value={r.field} disabled={disabled} aria-label={t('marketing.field')} onChange={(e) => set(i, changeField(meta, r, e.target.value))}>
              {!f && <option value={r.field}>{r.field}</option>}
              {fields.map((x) => <option key={x.field} value={x.field}>{fieldLabel(x)}</option>)}
            </Select>
            <Select value={r.op} disabled={disabled || !f} aria-label={t('marketing.operator')} onChange={(e) => set(i, changeOp(meta, r, e.target.value))}>
              {(f?.ops ?? [r.op]).map((o) => <option key={o} value={o}>{enumLabel('segmentOp', o)}</option>)}
            </Select>
            <div>
              {f && <ValueEditor field={f} rule={r} disabled={disabled} invalid={showErrors && !!err} tagSuggestions={tagSuggestions} onChange={(value) => set(i, { ...r, value })} />}
              {showErrors && err && <p className="mt-0.5 text-xs text-red-600">{tx(`marketing.ruleErrors.${err.key}`, err.params)}</p>}
            </div>
            {!disabled && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => onChange(rules.filter((_, j) => j !== i))} />}
          </div>
        );
      })}
      {!disabled && (
        <Button size="sm" variant="secondary" icon={<Plus className="h-4 w-4" />} disabled={rules.length >= maxRules || fields.length === 0}
          title={rules.length >= maxRules ? t('marketing.maxRules', { max: maxRules }) : undefined}
          onClick={() => { const nr = newRule(meta, entityType); if (nr) onChange([...rules, nr]); }}>
          {t('marketing.addRule')}
        </Button>
      )}
    </div>
  );
}
