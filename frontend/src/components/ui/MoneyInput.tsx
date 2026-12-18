import { forwardRef, type InputHTMLAttributes } from 'react';
import { formatMoneyInput, parseMoneyInput } from '@/lib/refunds';
import { Input } from './form';

type Props = Omit<InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange' | 'type'> & {
  value: number | null | undefined;
  onChange: (value: number | null) => void;
  invalid?: boolean;
};

/** Whole-VND amount shown with thousands separators ("1.250.000 ₫") while typing. */
export const MoneyInput = forwardRef<HTMLInputElement, Props>(function MoneyInput({ value, onChange, ...rest }, ref) {
  return (
    <div className="relative">
      <Input ref={ref} type="text" inputMode="numeric" autoComplete="off" className="pr-8 text-right tabular-nums" {...rest}
        value={formatMoneyInput(value)} onChange={(e) => onChange(parseMoneyInput(e.target.value))} />
      <span className="pointer-events-none absolute inset-y-0 right-3 flex items-center text-sm text-slate-400">₫</span>
    </div>
  );
});
