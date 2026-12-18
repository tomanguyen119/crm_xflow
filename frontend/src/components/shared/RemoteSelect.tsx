import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ChevronDown, X } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api, type Paged, type QueryParams } from '@/lib/api';
import { normalizePaged, useDebounced } from '@/lib/hooks';
import { inputClass } from '@/components/ui/form';
import { Spinner } from '@/components/ui/states';

export interface RemoteSelectProps<T> {
  /** list endpoint, e.g. "customers" */
  path: string;
  value: number | null | undefined;
  onChange: (id: number | null, item: T | null) => void;
  getLabel: (item: T) => string;
  getId?: (item: T) => number;
  extraQuery?: QueryParams;
  placeholder?: string;
  disabled?: boolean;
  invalid?: boolean;
  /** label of the current value when known (avoids a GET {id}) */
  initialLabel?: string | null;
  /** when false the GET {id} lookup for the current value is skipped */
  lookupById?: boolean;
  id?: string;
}

/** Searchable select backed by a paged list endpoint (`?search=`). */
export function RemoteSelect<T>({ path, value, onChange, getLabel, getId = (x) => (x as { id: number }).id, extraQuery, placeholder, disabled, invalid, initialLabel, lookupById = true, id }: RemoteSelectProps<T>) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const [label, setLabel] = useState<string | null>(initialLabel ?? null);
  const search = useDebounced(text, 300);
  const box = useRef<HTMLDivElement>(null);

  const list = useQuery({
    queryKey: [path, 'picker', search, extraQuery],
    queryFn: ({ signal }) => api.get<Paged<T> | T[]>(path, { page: 1, pageSize: 20, search: search || undefined, ...extraQuery }, signal).then((d) => normalizePaged(d).items),
    enabled: open && !disabled,
  });

  const current = useQuery({
    queryKey: [path, value, 'label'],
    queryFn: () => api.get<T>(`${path}/${value}`),
    enabled: !!value && !label && lookupById,
    retry: false,
  });

  useEffect(() => {
    if (current.data) setLabel(getLabel(current.data));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [current.data]);
  useEffect(() => {
    if (!value) setLabel(null);
    else if (initialLabel) setLabel(initialLabel);
  }, [value, initialLabel]);

  useEffect(() => {
    const onDoc = (e: MouseEvent) => {
      if (box.current && !box.current.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);

  const display = value ? label ?? `#${value}` : '';
  return (
    <div className="relative" ref={box}>
      <div className="relative">
        <input
          id={id}
          className={clsx(inputClass, 'pr-14', invalid && 'border-red-400')}
          value={open ? text : display}
          placeholder={placeholder ?? t('common.select')}
          disabled={disabled}
          onFocus={() => {
            setOpen(true);
            setText('');
          }}
          onChange={(e) => {
            setText(e.target.value);
            setOpen(true);
          }}
        />
        <div className="absolute right-2 top-1.5 flex items-center gap-1 text-slate-400">
          {value && !disabled ? (
            <button type="button" aria-label={t('common.reset')} onClick={() => { onChange(null, null); setLabel(null); }} className="hover:text-slate-600">
              <X className="h-4 w-4" />
            </button>
          ) : null}
          <ChevronDown className="h-4 w-4" />
        </div>
      </div>
      {open && !disabled && (
        <div className="absolute z-30 mt-1 max-h-64 w-full overflow-y-auto rounded-md border border-slate-200 bg-white py-1 text-sm shadow-lg">
          {list.isLoading ? (
            <div className="flex justify-center py-3"><Spinner className="h-4 w-4" /></div>
          ) : list.error ? (
            <div className="px-3 py-2 text-xs text-red-600">{t('errors.forbidden')}</div>
          ) : (list.data ?? []).length === 0 ? (
            <div className="px-3 py-2 text-slate-500">{t('topbar.noResults')}</div>
          ) : (
            list.data!.map((item) => (
              <button
                type="button"
                key={getId(item)}
                className={clsx('block w-full px-3 py-1.5 text-left hover:bg-brand-50', getId(item) === value && 'bg-brand-50 font-medium')}
                onClick={() => {
                  onChange(getId(item), item);
                  setLabel(getLabel(item));
                  setOpen(false);
                }}
              >
                {getLabel(item)}
              </button>
            ))
          )}
        </div>
      )}
    </div>
  );
}
