import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { FileUp, Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { LeadGrades, LeadStatuses, ProductLines, RequestTypes } from '@/lib/codes';
import { formatDate } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { Lead } from '@/types/models';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Input } from '@/components/ui/form';
import { GradeBadge, StatusBadge } from '@/components/ui/Badge';
import { UserSelect, useUserName } from '@/components/shared/pickers';
import { LeadFormDialog } from './LeadFormDialog';
import { LeadImportDialog } from './LeadImportDialog';
import { QualificationBadge, QualificationSelect } from './LeadQualification';

export default function LeadsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const { can } = useAuth();
  const nav = useNavigate();
  const userName = useUserName();
  const lp = useListParams({ sortBy: 'registeredAt' });
  const list = usePaged<Lead>('leads', lp.query);
  const [creating, setCreating] = useState(false);
  const [importing, setImporting] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader
        title={t('leads.title')}
        actions={<>
          {can(P.LeadsImport) && <Button variant="secondary" icon={<FileUp className="h-4 w-4" />} onClick={() => setImporting(true)}>{t('leads.import')}</Button>}
          {can(P.LeadsCreate) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('leads.create')}</Button>}
        </>}
      />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} placeholder={t('leads.search')} onReset={lp.reset}>
          <FilterItem label={t('leads.status')}><EnumSelect group="leadStatus" codes={LeadStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('leads.grade')} className="w-28"><EnumSelect group="grade" codes={LeadGrades} placeholder={t('common.all')} value={f.grade ?? ''} onChange={(e) => lp.setFilter('grade', e.target.value)} /></FilterItem>
          <FilterItem label={t('discoveryUi.qualification')} className="w-40"><QualificationSelect value={f.qualification ?? ''} onChange={(v) => lp.setFilter('qualification', v)} /></FilterItem>
          <FilterItem label={t('leads.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine ?? ''} onChange={(e) => lp.setFilter('productLine', e.target.value)} /></FilterItem>
          <FilterItem label={t('leads.requestType')}><EnumSelect group="requestType" codes={RequestTypes} placeholder={t('common.all')} value={f.requestType ?? ''} onChange={(e) => lp.setFilter('requestType', e.target.value)} /></FilterItem>
          <FilterItem label={t('leads.sourceWebsite')} className="w-32"><Input value={f.sourceWebsite ?? ''} onChange={(e) => lp.setFilter('sourceWebsite', e.target.value)} /></FilterItem>
          <FilterItem label={t('leads.owner')}><UserSelect value={f.ownerUserId ? Number(f.ownerUserId) : null} onChange={(v) => lp.setFilter('ownerUserId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
          <FilterItem label={t('common.from')} className="w-36"><Input type="date" value={f.from ?? ''} onChange={(e) => lp.setFilter('from', e.target.value)} /></FilterItem>
          <FilterItem label={t('common.to')} className="w-36"><Input type="date" value={f.to ?? ''} onChange={(e) => lp.setFilter('to', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<Lead>
          rows={list.data?.items}
          loading={list.isLoading}
          fetching={list.isFetching}
          error={list.error}
          onRetry={() => void list.refetch()}
          sortBy={lp.params.sortBy}
          sortDesc={lp.params.sortDesc}
          onSort={lp.toggleSort}
          onRowClick={(l) => nav(`/leads/${l.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), sortable: true, render: (l) => <span className="font-mono text-xs text-slate-500">{l.code ?? l.id}</span> },
            { key: 'fullName', header: t('leads.fullName'), sortable: true, render: (l) => <div><div className="font-medium text-slate-800">{l.fullName || '—'}</div><div className="text-xs text-slate-500">{l.companyName}</div></div> },
            { key: 'contact', header: t('common.phone'), render: (l) => <div className="text-xs"><div>{l.phone}</div><div className="text-slate-500">{l.email}</div></div> },
            { key: 'productLine', header: t('leads.productLine'), sortable: true, render: (l) => label('productLine', l.productLine) },
            { key: 'requestType', header: t('leads.requestType'), render: (l) => label('requestType', l.requestType) },
            { key: 'sourceWebsite', header: t('leads.sourceWebsite'), render: (l) => l.sourceWebsite || label('sourceChannel', l.sourceChannel) },
            { key: 'status', header: t('leads.status'), sortable: true, render: (l) => <StatusBadge group="leadStatus" code={l.status} /> },
            { key: 'score', header: t('leads.score'), sortable: true, render: (l) => <GradeBadge score={l.score} grade={l.grade} /> },
            { key: 'qualification', header: t('discoveryUi.qualification'), render: (l) => <QualificationBadge value={l.qualification} /> },
            { key: 'ownerUserId', header: t('leads.owner'), render: (l) => (l.ownerUserId ? userName(l.ownerUserId, l.ownerName) : <span className="text-slate-400">{t('common.unassigned')}</span>) },
            { key: 'registeredAt', header: t('leads.registeredAt'), sortable: true, render: (l) => formatDate(l.registeredAt ?? l.createdAt) },
          ]}
        />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <LeadFormDialog open={creating} onClose={() => setCreating(false)} onSaved={(id) => nav(`/leads/${id}`)} />
      <LeadImportDialog open={importing} onClose={() => setImporting(false)} />
    </div>
  );
}
