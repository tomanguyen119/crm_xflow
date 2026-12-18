import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { Search } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api, type Paged } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { normalizePaged, useDebounced } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Spinner } from '@/components/ui/states';
import type { Customer, Lead, Opportunity } from '@/types/models';

interface Hit { key: string; group: string; title: string; sub?: string; to: string }

export function GlobalSearch() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const [text, setText] = useState('');
  const [open, setOpen] = useState(false);
  const q = useDebounced(text.trim(), 300);
  const box = useRef<HTMLDivElement>(null);
  const enabled = q.length >= 2;

  const search = useQuery({
    queryKey: ['global-search', q],
    enabled,
    queryFn: async ({ signal }) => {
      const params = { search: q, page: 1, pageSize: 5 };
      const tasks: Promise<Hit[]>[] = [];
      if (can(P.LeadsView))
        tasks.push(api.get<Paged<Lead>>('leads', params, signal).then((d) => normalizePaged(d).items.map((l) => ({ key: `l${l.id}`, group: t('topbar.searchLeads'), title: l.fullName || l.companyName || l.code || `#${l.id}`, sub: [l.code, l.companyName, l.email].filter(Boolean).join(' · '), to: `/leads/${l.id}` }))).catch(() => []));
      if (can(P.CustomersView))
        tasks.push(api.get<Paged<Customer>>('customers', params, signal).then((d) => normalizePaged(d).items.map((c) => ({ key: `c${c.id}`, group: t('topbar.searchCustomers'), title: c.name, sub: [c.code, c.taxCode].filter(Boolean).join(' · '), to: `/customers/${c.id}` }))).catch(() => []));
      if (can(P.OpportunitiesView))
        tasks.push(api.get<Paged<Opportunity>>('opportunities', params, signal).then((d) => normalizePaged(d).items.map((o) => ({ key: `o${o.id}`, group: t('topbar.searchOpportunities'), title: o.name, sub: [o.code, o.customerName].filter(Boolean).join(' · '), to: `/opportunities/${o.id}` }))).catch(() => []));
      return (await Promise.all(tasks)).flat();
    },
  });

  useEffect(() => {
    const onDoc = (e: MouseEvent) => box.current && !box.current.contains(e.target as Node) && setOpen(false);
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);

  const hits = search.data ?? [];
  const groups = [...new Set(hits.map((h) => h.group))];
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
          ) : search.isFetching && !hits.length ? (
            <div className="flex justify-center py-3"><Spinner className="h-4 w-4" /></div>
          ) : hits.length === 0 ? (
            <div className="px-3 py-2 text-slate-500">{t('topbar.noResults')}</div>
          ) : (
            groups.map((g) => (
              <div key={g}>
                <div className="px-3 pb-0.5 pt-2 text-[11px] font-semibold uppercase text-slate-400">{g}</div>
                {hits.filter((h) => h.group === g).map((h) => (
                  <button key={h.key} type="button" className="block w-full px-3 py-1.5 text-left hover:bg-brand-50" onClick={() => { nav(h.to); setOpen(false); setText(''); }}>
                    <div className="truncate font-medium text-slate-800">{h.title}</div>
                    {h.sub && <div className="truncate text-xs text-slate-500">{h.sub}</div>}
                  </button>
                ))}
              </div>
            ))
          )}
        </div>
      )}
    </div>
  );
}
