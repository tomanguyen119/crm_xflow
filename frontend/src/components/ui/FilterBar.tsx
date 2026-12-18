import { useEffect, useState, type ReactNode } from 'react';
import { Search, RotateCcw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useDebounced } from '@/lib/hooks';
import { Button } from './Button';
import { inputClass } from './form';

/** Search box (debounced) + arbitrary filter controls + reset. */
export function FilterBar({ search, onSearch, placeholder, children, onReset }: { search?: string; onSearch?: (s: string) => void; placeholder?: string; children?: ReactNode; onReset?: () => void }) {
  const { t } = useTranslation();
  const [text, setText] = useState(search ?? '');
  const debounced = useDebounced(text);
  useEffect(() => {
    if (onSearch && debounced !== (search ?? '')) onSearch(debounced);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);
  useEffect(() => {
    setText(search ?? '');
  }, [search]);
  return (
    <div className="flex flex-wrap items-end gap-2 border-b border-slate-100 p-3">
      {onSearch && (
        <div className="relative min-w-[220px] flex-1">
          <Search className="pointer-events-none absolute left-2.5 top-2 h-4 w-4 text-slate-400" />
          <input className={`${inputClass} pl-8`} value={text} placeholder={placeholder ?? t('common.searchPlaceholder')} onChange={(e) => setText(e.target.value)} aria-label={t('common.search')} />
        </div>
      )}
      {children}
      {onReset && (
        <Button variant="ghost" size="sm" icon={<RotateCcw className="h-3.5 w-3.5" />} onClick={onReset}>
          {t('common.reset')}
        </Button>
      )}
    </div>
  );
}

export function FilterItem({ label, children, className = 'w-40' }: { label: ReactNode; children: ReactNode; className?: string }) {
  return (
    <label className={`flex flex-col gap-0.5 text-xs text-slate-500 ${className}`}>
      {label}
      {children}
    </label>
  );
}
