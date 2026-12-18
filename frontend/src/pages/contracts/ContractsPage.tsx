import { useNavigate } from 'react-router-dom';
import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { ContractStatuses } from '@/lib/codes';
import { formatDate, formatMoney } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Contract } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect } from '@/components/ui/form';
import { StatusBadge } from '@/components/ui/Badge';
import { CustomerSelect } from '@/components/shared/pickers';

export default function ContractsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const nav = useNavigate();
  const lp = useListParams({ sortBy: 'createdAt' });
  const list = usePaged<Contract>('contracts', lp.query);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('contracts.title')} actions={can(P.ContractsCreate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => nav('/contracts/new')}>{t('contracts.fromQuotation')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="contractStatus" codes={ContractStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('contracts.customer')} className="w-60"><CustomerSelect value={f.customerId ? Number(f.customerId) : null} onChange={(v) => lp.setFilter('customerId', v ? String(v) : '')} /></FilterItem>
        </FilterBar>
        <DataTable<Contract>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(c) => nav(`/contracts/${c.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), sortable: true, render: (c) => <div className="font-mono text-xs text-slate-500">{c.code}<div>{c.contractNumber}</div></div> },
            { key: 'title', header: t('contracts.titleField'), sortable: true, render: (c) => <span className="font-medium text-slate-800">{c.title}</span> },
            { key: 'customerName', header: t('contracts.customer'), render: (c) => c.customerName ?? `#${c.customerId}` },
            { key: 'contractType', header: t('contracts.type'), render: (c) => label('contractType', c.contractType) },
            { key: 'status', header: t('common.status'), sortable: true, render: (c) => <StatusBadge group="contractStatus" code={c.status} /> },
            { key: 'startDate', header: t('contracts.startDate'), sortable: true, render: (c) => formatDate(c.startDate) },
            { key: 'endDate', header: t('contracts.endDate'), render: (c) => formatDate(c.endDate) },
            { key: 'totalAmount', header: t('common.total'), sortable: true, align: 'right', render: (c) => formatMoney(c.totalAmount, c.currency) },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
    </div>
  );
}
