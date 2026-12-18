import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { Search } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useDebounced } from '@/lib/hooks';
import { safeLink, searchStatusLabel, type GlobalSearchResult } from '@/lib/workspace';
import { Spinner } from '@/components/ui/states';

export function GlobalSearch() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const q = useDebounced(text.trim(), 300);
  const box = useRef<HTMLDivElement>(null);
  const enabled = q.length >= 2;

  // one call: the server searches every entity group the user may open (same permissions and data scope as each list screen)
  const search = useQuery({
    queryKey: ['global-search', q],
    enabled,
    queryFn: ({ signal }) => api.get<GlobalSearchResult>('search', { q, limit: 5 }, signal),
  });

  useEffect(() => {
    const onDoc = (e: MouseEvent) => box.current && !box.current.contains(e.target as Node) && setOpen(false);
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);

  const groups = (search.data?.groups ?? []).filter((g) => g.items.length > 0);
  const go = (link: string) => { const to = safeLink(link); if (to) nav(to); setOpen(false); setText(''); };
  return (
    <div className="relative w-full max-w-md" ref={box}>
      <Search className="pointer-events-none absolute left-3 top-2.5 h-4 w-4 text-slate-400" />
      <input
        className="h-9 w-full rounded-lg border border-slate-200 bg-slate-50 pl-9 pr-3 text-sm placeholder:text-slate-400 focus:border-brand-400 focus:bg-white focus:outline-none focus:ring-1 focus:ring-brand-400"
        placeholder={t('topbar.searchPlaceholder')}
        value={text}
        onFocus={() => setOpen(true)}
        onChange={(e) => { setText(e.target.value); setOpen(true); }}
        aria-label={t('common.search')}
      />
      {open && text.trim().length > 0 && (
        <div className="absolute z-50 mt-1 w-full rounded-lg border border-slate-200 bg-white py-1 text-sm shadow-xl">
          {!enabled ? (
            <div className="px-3 py-2 text-slate-500">{t('topbar.typeToSearch')}</div>
          ) : search.isFetching && !groups.length ? (
            <div className="flex justify-center py-3"><Spinner className="h-4 w-4" /></div>
          ) : groups.length === 0 ? (
            <div className="px-3 py-2 text-slate-500">{t('topbar.noResults')}</div>
          ) : (
            <div className="max-h-[70vh] overflow-y-auto">
              {groups.map((g) => (
                <div key={g.key} data-testid={`search-group-${g.key}`}>
                  <div className="flex justify-between px-3 pb-0.5 pt-2 text-[11px] font-semibold uppercase text-slate-400">
                    <span>{t(`workspace.search.groups.${g.key}` as never, { defaultValue: g.key })}</span>
                    {g.total > g.items.length && <span className="normal-case">{t('workspace.search.shownOf', { shown: g.items.length, total: g.total })}</span>}
                  </div>
                  {g.items.map((h) => (
                    <button key={`${g.key}-${h.id}`} type="button" className="block w-full px-3 py-1.5 text-left hover:bg-brand-50" onClick={() => go(h.link)}>
                      <div className="truncate font-medium text-slate-800">{h.title}</div>
                      {(h.subtitle || h.status) && <div className="truncate text-xs text-slate-500">{[h.subtitle, searchStatusLabel(g.key, h.status)].filter(Boolean).join(' · ')}</div>}
                    </button>
                  ))}
                </div>
              ))}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
