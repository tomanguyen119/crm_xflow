import { useNavigate } from 'react-router-dom';
import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { QuotationStatuses } from '@/lib/codes';
import { formatDate, formatMoney } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Quotation } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect } from '@/components/ui/form';
import { StatusBadge } from '@/components/ui/Badge';
import { CustomerSelect, useUserName } from '@/components/shared/pickers';

export default function QuotationsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  const lp = useListParams({ sortBy: 'issueDate' });
  const list = usePaged<Quotation>('quotations', lp.query);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('quotations.title')} actions={can(P.QuotationsCreate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => nav('/quotations/new')}>{t('quotations.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="quotationStatus" codes={QuotationStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('quotations.customer')} className="w-60"><CustomerSelect value={f.customerId ? Number(f.customerId) : null} onChange={(v) => lp.setFilter('customerId', v ? String(v) : '')} /></FilterItem>
        </FilterBar>
        <DataTable<Quotation>
          rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy} sortDesc={lp.params.sortDesc} onSort={lp.toggleSort} onRowClick={(q) => nav(`/quotations/${q.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), sortable: true, render: (q) => <span className="font-mono text-xs text-slate-500">{q.code} · v{q.versionNo}</span> },
            { key: 'title', header: t('quotations.titleField'), sortable: true, render: (q) => <span className="font-medium text-slate-800">{q.title}</span> },
            { key: 'customerName', header: t('quotations.customer'), render: (q) => q.customerName ?? `#${q.customerId}` },
            { key: 'quotationType', header: t('quotations.type'), render: (q) => label('quotationType', q.quotationType) },
            { key: 'status', header: t('common.status'), sortable: true, render: (q) => <StatusBadge group="quotationStatus" code={q.status} /> },
            { key: 'issueDate', header: t('quotations.issueDate'), sortable: true, render: (q) => formatDate(q.issueDate) },
            { key: 'validUntil', header: t('quotations.validUntil'), render: (q) => formatDate(q.validUntil) },
            { key: 'totalAmount', header: t('quotations.totalAmount'), sortable: true, align: 'right', render: (q) => formatMoney(q.totalAmount, q.currency) },
            { key: 'owner', header: t('quotations.owner'), render: (q) => userName(q.ownerUserId, q.ownerName) },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
    </div>
  );
}
