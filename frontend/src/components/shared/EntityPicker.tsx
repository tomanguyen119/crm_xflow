import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ChevronDown, X } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api, type Paged, type QueryParams } from '@/lib/api';
import { normalizePaged, useDebounced } from '@/lib/hooks';
import { inputClass } from '@/components/ui/form';
import { Spinner } from '@/components/ui/states';

export interface EntityPickerProps<T> {
  /** Paged list endpoint searched with `?search=`, e.g. "contracts". */
  path: string;
  value: number | null | undefined;
  onChange: (id: number | null, item: T | null) => void;
  /** Main label of an item (shown in the input once selected), e.g. "HD001 · Title". */
  getLabel: (item: T) => string;
  /** Optional second line in the dropdown (customer, status…). */
  getDescription?: (item: T) => ReactNode;
  getId?: (item: T) => number;
  extraQuery?: QueryParams;
  placeholder?: string;
  disabled?: boolean;
  invalid?: boolean;
  /** Label of the current value when the caller already knows it (skips the lookup). */
  initialLabel?: string | null;
  /** Resolves the label of an existing id. Defaults to GET `{path}/{id}` + getLabel; false disables the lookup. */
  lookup?: ((id: number) => Promise<string>) | false;
  /** @deprecated use `lookup={false}` */
  lookupById?: boolean;
  debounceMs?: number;
  pageSize?: number;
  id?: string;
  'aria-label'?: string;
}

/**
 * What the closed picker shows for the current value: the known label (selected item, caller-provided label or the
 * looked-up one), an ellipsis while the lookup runs, and the bare `#id` only when the record cannot be resolved.
 */
export function pickerLabel(value: number | null | undefined, known: { selected?: string | null; initial?: string | null; fetched?: string | null; loading?: boolean }): string {
  if (!value) return '';
  const label = known.selected || known.initial || known.fetched;
  if (label) return label;
  return known.loading ? '…' : `#${value}`;
}

/** Searchable async select over a paged list endpoint: debounced search, keyboard navigation, label of an existing id. */
export function EntityPicker<T>({
  path, value, onChange, getLabel, getDescription, getId = (x) => (x as { id: number }).id, extraQuery, placeholder, disabled, invalid, initialLabel,
  lookup, lookupById = true, debounceMs = 300, pageSize = 20, id, 'aria-label': ariaLabel,
}: EntityPickerProps<T>) {
  const { t } = useTranslation();
  const listId = useId();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState('');
  const [active, setActive] = useState(0);
  const [selected, setSelected] = useState<{ id: number; label: string } | null>(null);
  const search = useDebounced(text.trim(), debounceMs);
  const box = useRef<HTMLDivElement>(null);
  const listRef = useRef<HTMLUListElement>(null);

  const list = useQuery({
    queryKey: [path, 'picker', search, extraQuery, pageSize],
    queryFn: ({ signal }) => api.get<Paged<T> | T[]>(path, { page: 1, pageSize, search: search || undefined, ...extraQuery }, signal).then((d) => normalizePaged(d).items),
    enabled: open && !disabled,
  });
  const items = list.data ?? [];

  const knownSelected = selected && selected.id === value ? selected.label : null;
  const canLookup = lookup !== false && lookupById;
  const current = useQuery({
    queryKey: [path, value, 'label'],
    queryFn: () => (typeof lookup === 'function' ? lookup(value!) : api.get<T>(`${path}/${value}`).then(getLabel)),
    enabled: !!value && !knownSelected && !initialLabel && canLookup,
    retry: false,
    staleTime: 5 * 60_000,
  });

  useEffect(() => { setActive(0); }, [search, open]);
  useEffect(() => {
    const onDoc = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);
  useEffect(() => {
    if (!open) return;
    (listRef.current?.children[active] as HTMLElement | undefined)?.scrollIntoView?.({ block: 'nearest' });
  }, [active, open]);

  const choose = (item: T) => {
    const label = getLabel(item);
    setSelected({ id: getId(item), label });
    onChange(getId(item), item);
    setOpen(false);
    setText('');
  };
  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown') { e.preventDefault(); if (!open) setOpen(true); else setActive((a) => Math.min(a + 1, items.length - 1)); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive((a) => Math.max(a - 1, 0)); }
    else if (e.key === 'Enter') { if (open && items[active]) { e.preventDefault(); choose(items[active]); } }
    else if (e.key === 'Escape') { if (open) { e.preventDefault(); setOpen(false); setText(''); } }
    else if (e.key === 'Tab') setOpen(false);
  };

  const display = pickerLabel(value, { selected: knownSelected, initial: initialLabel, fetched: current.data, loading: current.isLoading && current.fetchStatus !== 'idle' });
  const optionId = (i: number) => `${listId}-opt-${i}`;
  return (
    <div className="relative" ref={box} data-testid="entity-picker">
      <div className="relative">
        <input
          id={id}
          role="combobox"
          aria-expanded={open}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={open && items[active] ? optionId(active) : undefined}
          aria-label={ariaLabel}
          autoComplete="off"
          className={clsx(inputClass, 'pr-14', invalid && 'border-red-400')}
          value={open ? text : display}
          placeholder={open && display ? display : placeholder ?? t('common.select')}
          disabled={disabled}
          onFocus={() => { setOpen(true); setText(''); }}
          onChange={(e) => { setText(e.target.value); setOpen(true); }}
          onKeyDown={onKeyDown}
        />
        <div className="absolute right-2 top-1.5 flex items-center gap-1 text-slate-400">
          {value && !disabled ? (
            <button type="button" aria-label={t('common.reset')} onClick={() => { onChange(null, null); setSelected(null); }} className="hover:text-slate-600">
              <X className="h-4 w-4" />
            </button>
          ) : null}
          <ChevronDown className="h-4 w-4" />
        </div>
      </div>
      {open && !disabled && (
        <div className="absolute z-30 mt-1 max-h-72 w-full overflow-y-auto rounded-md border border-slate-200 bg-white py-1 text-sm shadow-lg">
          {list.isLoading ? (
            <div className="flex justify-center py-3"><Spinner className="h-4 w-4" /></div>
          ) : list.error ? (
            <div className="px-3 py-2 text-xs text-red-600">{t('errors.forbidden')}</div>
          ) : items.length === 0 ? (
            <div className="px-3 py-2 text-slate-500">{t('topbar.noResults')}</div>
          ) : (
            <ul role="listbox" id={listId} ref={listRef}>
              {items.map((item, i) => (
                <li
                  key={getId(item)}
                  id={optionId(i)}
                  role="option"
                  aria-selected={getId(item) === value}
                  className={clsx('cursor-pointer px-3 py-1.5', i === active ? 'bg-brand-50' : 'hover:bg-slate-50', getId(item) === value && 'font-medium text-brand-800')}
                  onMouseEnter={() => setActive(i)}
                  onMouseDown={(e) => { e.preventDefault(); choose(item); }}
                >
                  <div className="truncate">{getLabel(item)}</div>
                  {getDescription && <div className="truncate text-xs text-slate-500">{getDescription(item)}</div>}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}
