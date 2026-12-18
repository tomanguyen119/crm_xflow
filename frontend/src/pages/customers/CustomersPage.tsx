import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { CustomerStatuses } from '@/lib/codes';
import { formatDate } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Customer } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input } from '@/components/ui/form';
import { StatusBadge } from '@/components/ui/Badge';
import { UserSelect, useUserName } from '@/components/shared/pickers';
import { CustomerFormDialog } from './CustomerFormDialog';

export default function CustomersPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  const lp = useListParams({ sortBy: 'createdAt' });
  const list = usePaged<Customer>('customers', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('customers.title')} actions={can(P.CustomersCreate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('customers.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="customerStatus" codes={CustomerStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('customers.industry')}><Input value={f.industry ?? ''} onChange={(e) => lp.setFilter('industry', e.target.value)} /></FilterItem>
          <FilterItem label={t('customers.province')}><Input value={f.province ?? ''} onChange={(e) => lp.setFilter('province', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.owner')}><UserSelect value={f.ownerUserId ? Number(f.ownerUserId) : null} onChange={(v) => lp.setFilter('ownerUserId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
        </FilterBar>
        <DataTable<Customer>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(c) => nav(`/customers/${c.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), sortable: true, render: (c) => <span className="font-mono text-xs text-slate-500">{c.code}</span> },
            { key: 'name', header: t('customers.name'), sortable: true, render: (c) => <span className="font-medium text-slate-800">{c.name}</span> },
            { key: 'taxCode', header: t('customers.taxCode') },
            { key: 'industry', header: t('customers.industry') },
            { key: 'province', header: t('customers.province') },
            { key: 'phone', header: t('common.phone') },
            { key: 'status', header: t('common.status'), sortable: true, render: (c) => <StatusBadge group="customerStatus" code={c.status} /> },
            { key: 'ownerUserId', header: t('common.owner'), render: (c) => userName(c.ownerUserId, c.ownerName) },
            { key: 'createdAt', header: t('common.createdAt'), sortable: true, render: (c) => formatDate(c.createdAt) },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <CustomerFormDialog open={creating} onClose={() => setCreating(false)} onSaved={(id) => nav(`/customers/${id}`)} />
    </div>
  );
}
