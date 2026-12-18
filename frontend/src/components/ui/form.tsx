import { forwardRef, useId, useLayoutEffect, useRef, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from 'react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { enumLabel, type EnumGroup } from '@/lib/i18n-helpers';

export const inputClass =
  'block w-full rounded-md border border-slate-300 bg-white px-3 py-1.5 text-sm text-slate-800 shadow-sm placeholder:text-slate-400 focus:border-brand-500 focus:outline-none focus:ring-1 focus:ring-brand-500 disabled:bg-slate-100 disabled:text-slate-500';

interface FieldProps {
  label?: ReactNode;
  error?: string;
  hint?: ReactNode;
  required?: boolean;
  className?: string;
  children: ReactNode;
  htmlFor?: string;
}

/**
 * Label + control + error/hint. The label is linked to the control for screen readers (and getByLabel): with `htmlFor`
 * when given, otherwise automatically when the field contains exactly one input/select/textarea (custom controls such
 * as pickers and money inputs included). The error/hint text is linked with aria-describedby, errors set aria-invalid.
 */
export function Field({ label, error, hint, required, className, children, htmlFor }: FieldProps) {
  const autoId = useId();
  const box = useRef<HTMLDivElement>(null);
  const [labelId, msgId] = [`${autoId}-label`, `${autoId}-msg`];
  const hasMsg = !!error || !!hint;
  useLayoutEffect(() => {
    const controls = box.current?.querySelectorAll<HTMLElement>('input:not([type=hidden]), select, textarea');
    if (!controls || controls.length !== 1) return;
    const el = controls[0];
    if (!htmlFor && label && !el.getAttribute('aria-label') && !el.getAttribute('aria-labelledby')) el.setAttribute('aria-labelledby', labelId);
    if (hasMsg) el.setAttribute('aria-describedby', msgId); else el.removeAttribute('aria-describedby');
    if (error) el.setAttribute('aria-invalid', 'true'); else el.removeAttribute('aria-invalid');
  });
  return (
    <div ref={box} className={clsx('flex flex-col gap-1', className)}>
      {label && (
        <label id={labelId} htmlFor={htmlFor} className="text-xs font-medium text-slate-600">
          {label}
          {required && <span className="ml-0.5 text-red-500">*</span>}
        </label>
      )}
      {children}
      {error ? <p id={msgId} className="text-xs text-red-600">{error}</p> : hint ? <p id={msgId} className="text-xs text-slate-500">{hint}</p> : null}
    </div>
  );
}

export const Input = forwardRef<HTMLInputElement, InputHTMLAttributes<HTMLInputElement> & { invalid?: boolean }>(function Input(
  { className, invalid, ...rest },
  ref,
) {
  return <input ref={ref} className={clsx(inputClass, invalid && 'border-red-400', className)} {...rest} />;
});

export const Textarea = forwardRef<HTMLTextAreaElement, TextareaHTMLAttributes<HTMLTextAreaElement> & { invalid?: boolean }>(function Textarea(
  { className, invalid, rows = 3, ...rest },
  ref,
) {
  return <textarea ref={ref} rows={rows} className={clsx(inputClass, invalid && 'border-red-400', className)} {...rest} />;
});

export const Select = forwardRef<HTMLSelectElement, SelectHTMLAttributes<HTMLSelectElement> & { invalid?: boolean }>(function Select(
  { className, invalid, children, ...rest },
  ref,
) {
  return (
    <select ref={ref} className={clsx(inputClass, 'pr-8', invalid && 'border-red-400', className)} {...rest}>
      {children}
    </select>
  );
});

type EnumSelectProps = SelectHTMLAttributes<HTMLSelectElement> & {
  group: EnumGroup;
  codes: readonly (string | number)[];
  placeholder?: string | false;
  invalid?: boolean;
};

/** <select> over a fixed list of codes (Codes.cs / CHECK constraints) with translated labels. */
export const EnumSelect = forwardRef<HTMLSelectElement, EnumSelectProps>(function EnumSelect({ group, codes, placeholder, ...rest }, ref) {
  const { t } = useTranslation();
  return (
    <Select ref={ref} {...rest}>
      {placeholder !== false && <option value="">{placeholder ?? t('common.select')}</option>}
      {codes.map((c) => (
        <option key={c} value={c}>
          {enumLabel(group, String(c))}
        </option>
      ))}
    </Select>
  );
});

export const Checkbox = forwardRef<HTMLInputElement, InputHTMLAttributes<HTMLInputElement> & { label: ReactNode }>(function Checkbox(
  { label, className, ...rest },
  ref,
) {
  return (
    <label className={clsx('inline-flex cursor-pointer items-center gap-2 text-sm text-slate-700', className)}>
      <input ref={ref} type="checkbox" className="h-4 w-4 rounded border-slate-300 text-brand-700 focus:ring-brand-500" {...rest} />
      {label}
    </label>
  );
});

export function Toggle({ checked, onChange, disabled, label }: { checked: boolean; onChange: (v: boolean) => void; disabled?: boolean; label?: ReactNode }) {
  return (
    <label className="inline-flex cursor-pointer items-center gap-2 text-sm text-slate-700">
      <button
        type="button"
        role="switch"
        aria-checked={checked}
        disabled={disabled}
        onClick={() => onChange(!checked)}
        className={clsx('relative h-5 w-9 rounded-full transition-colors disabled:opacity-50', checked ? 'bg-brand-700' : 'bg-slate-300')}
      >
        <span className={clsx('absolute top-0.5 h-4 w-4 rounded-full bg-white shadow transition-transform', checked ? 'translate-x-4' : 'translate-x-0.5')} />
      </button>
      {label}
    </label>
  );
}
