import { useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { Columns3, List, Plus } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { OpportunityStages } from '@/lib/codes';
import { formatDate, formatMoney } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Opportunity } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect } from '@/components/ui/form';
import { StatusBadge } from '@/components/ui/Badge';
import { CustomerSelect, ProductSelect, UserSelect, useUserName } from '@/components/shared/pickers';
import { Kanban } from './Kanban';
import { OpportunityFormDialog } from './OpportunityFormDialog';

const VIEW_KEY = 'xflow.oppView';

export default function OpportunitiesPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  // ?view=kanban|list (menu "Pipeline" / "Opportunities") wins over the last view remembered in this browser
  const [params, setParams] = useSearchParams();
  const urlView = params.get('view');
  const view: 'kanban' | 'list' = urlView === 'list' || urlView === 'kanban' ? urlView : localStorage.getItem(VIEW_KEY) === 'list' ? 'list' : 'kanban';
  const lp = useListParams({ sortBy: 'createdAt' });
  const list = usePaged<Opportunity>('opportunities', lp.query, view === 'list');
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  const pick = (k: string) => (f[k] ? Number(f[k]) : null);
  const switchView = (v: 'kanban' | 'list') => {
    localStorage.setItem(VIEW_KEY, v);
    const next = new URLSearchParams(params);
    next.set('view', v);
    setParams(next, { replace: true });
  };
  return (
    <div>
      <PageHeader
        title={view === 'kanban' ? t('opportunities.pipeline') : t('opportunities.title')}
        actions={<>
          <div className="inline-flex rounded-md border border-slate-300 bg-white p-0.5">
            {(['kanban', 'list'] as const).map((v) => (
              <button key={v} type="button" onClick={() => switchView(v)} className={clsx('inline-flex items-center gap-1 rounded px-2.5 py-1 text-sm', view === v ? 'bg-brand-700 text-white' : 'text-slate-600 hover:bg-slate-100')}>
                {v === 'kanban' ? <Columns3 className="h-4 w-4" /> : <List className="h-4 w-4" />}{v === 'kanban' ? t('opportunities.kanban') : t('opportunities.list')}
              </button>
            ))}
          </div>
          {can(P.OpportunitiesCreate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('opportunities.create')}</Button>}
        </>}
      />
      <Card bodyClassName="p-0" className="mb-3">
        <FilterBar search={view === 'list' ? lp.params.search : undefined} onSearch={view === 'list' ? lp.setSearch : undefined} onReset={lp.reset}>
          {view === 'list' && <FilterItem label={t('opportunities.stage')}><EnumSelect group="stage" codes={OpportunityStages} placeholder={t('common.all')} value={f.stage ?? ''} onChange={(e) => lp.setFilter('stage', e.target.value)} /></FilterItem>}
          <FilterItem label={t('common.owner')}><UserSelect value={pick('ownerUserId')} onChange={(v) => lp.setFilter('ownerUserId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
          <FilterItem label={t('opportunities.customer')} className="w-56"><CustomerSelect value={pick('customerId')} onChange={(v) => lp.setFilter('customerId', v ? String(v) : '')} /></FilterItem>
          <FilterItem label={t('opportunities.product')} className="w-48"><ProductSelect value={pick('productId')} onChange={(v) => lp.setFilter('productId', v ? String(v) : '')} /></FilterItem>
        </FilterBar>
      </Card>
      {view === 'kanban' ? (
        <Kanban filters={f} />
      ) : (
        <Card bodyClassName="p-0">
          <DataTable<Opportunity>
            rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
            sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(o) => nav(`/opportunities/${o.id}`)}
            columns={[
              { key: 'code', header: t('common.code'), sortable: true, render: (o) => <span className="font-mono text-xs text-slate-500">{o.code}</span> },
              { key: 'name', header: t('opportunities.name'), sortable: true, render: (o) => <span className="font-medium text-slate-800">{o.name}</span> },
              { key: 'customerName', header: t('opportunities.customer'), render: (o) => o.customerName ?? `#${o.customerId}` },
              { key: 'stage', header: t('opportunities.stage'), sortable: true, render: (o) => <StatusBadge group="stage" code={o.stage} /> },
              { key: 'estimatedValue', header: t('opportunities.estimatedValue'), sortable: true, align: 'right', render: (o) => formatMoney(o.estimatedValue, o.currency) },
              { key: 'probability', header: '%', align: 'right' },
              { key: 'expectedCloseDate', header: t('opportunities.expectedCloseDate'), sortable: true, render: (o) => formatDate(o.expectedCloseDate) },
              { key: 'ownerUserId', header: t('common.owner'), render: (o) => userName(o.ownerUserId, o.ownerName) },
            ]}
          />
          {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
        </Card>
      )}
      <OpportunityFormDialog open={creating} onClose={() => setCreating(false)} onSaved={(id) => nav(`/opportunities/${id}`)} />
    </div>
  );
}
