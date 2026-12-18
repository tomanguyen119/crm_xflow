import { useState } from 'react';
import { Plus } from 'lucide-react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { ProductLines, ProjectStatuses } from '@/lib/codes';
import { formatDate } from '@/lib/format';
import { useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { ProjectListItem } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { Checkbox, EnumSelect } from '@/components/ui/form';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { UserSelect } from '@/components/shared/pickers';
import { ProjectFormDialog } from './ProjectFormDialog';
import { filtersFromSearch } from '@/lib/drilldown';
import { PROJECT_DRILL_KEYS, ProjectBucketSelect } from '@/components/delivery/DrillFilters';

export function ProgressBar({ value, tone = 'brand' }: { value: number; tone?: 'brand' | 'accent' }) {
  const v = Math.max(0, Math.min(100, Number(value) || 0));
  return (
    <div className="flex items-center gap-2">
      <div className="h-1.5 w-24 overflow-hidden rounded-full bg-slate-200"><div style={{ width: `${v}%` }} className={tone === 'brand' ? 'h-full bg-brand-600' : 'h-full bg-accent-500'} /></div>
      <span className="text-xs tabular-nums text-slate-600">{Math.round(v)}%</span>
    </div>
  );
}

export default function ProjectsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const navigate = useNavigate();
  const { search } = useLocation();
  const lp = useListParams({ filters: filtersFromSearch(search, PROJECT_DRILL_KEYS) });
  const list = usePaged<ProjectListItem>('projects', lp.query);
  const [creating, setCreating] = useState(false);
  const f = lp.params.filters;
  return (
    <div>
      <PageHeader title={t('projects.title')} actions={can(P.ProjectsManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => setCreating(true)}>{t('projects.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')} className="w-48"><EnumSelect group="projectStatus" codes={ProjectStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <FilterItem label={t('projects.productLine')}><EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.all')} value={f.productLine ?? ''} onChange={(e) => lp.setFilter('productLine', e.target.value)} /></FilterItem>
          <FilterItem label={t('projects.pm')} className="w-48"><UserSelect value={f.projectManagerId ? Number(f.projectManagerId) : null} onChange={(v) => lp.setFilter('projectManagerId', v ? String(v) : '')} placeholder={t('common.all')} /></FilterItem>
          <FilterItem label={t('deliveryDash.bucket')} className="w-48"><ProjectBucketSelect value={f.bucket ?? ''} onChange={(v) => lp.setFilter('bucket', v)} /></FilterItem>
          <FilterItem label={'\u00a0'} className="w-auto"><Checkbox label={t('projects.delayedOnly')} checked={f.delayedOnly === 'true'} onChange={(e) => lp.setFilter('delayedOnly', e.target.checked ? 'true' : '')} /></FilterItem>
        </FilterBar>
        <DataTable<ProjectListItem> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()}
          onRowClick={(p) => navigate(`/projects/${p.id}`)} columns={[
            { key: 'code', header: t('common.code'), render: (p) => <span className="font-mono text-xs">{p.code}</span> },
            { key: 'name', header: t('projects.name'), render: (p) => <div><div className="font-medium text-slate-900">{p.name}</div><div className="text-xs text-slate-500">{p.customerName}</div></div> },
            { key: 'status', header: t('common.status'), render: (p) => <StatusBadge group="projectStatus" code={p.status} /> },
            { key: 'health', header: t('projects.health'), render: (p) => <StatusBadge group="health" code={p.healthStatus} /> },
            { key: 'progress', header: t('projects.progress'), render: (p) => <ProgressBar value={p.progressPercent} /> },
            { key: 'pm', header: t('projects.pm'), render: (p) => p.projectManagerName ?? '—' },
            { key: 'dates', header: t('projects.plannedEndDate'), render: (p) => <span className="text-xs">{formatDate(p.startDate)} → {formatDate(p.plannedEndDate)}</span> },
            { key: 'flags', header: '', render: (p) => (
              <div className="flex flex-wrap gap-1">
                {p.overdueTasks > 0 && <Badge tone="danger">{t('projects.overdueTasks')}: {p.overdueTasks}</Badge>}
                {p.waitingCustomerTasks > 0 && <Badge tone="warning">{t('projects.waitingCustomer')}: {p.waitingCustomerTasks}</Badge>}
              </div>
            ) },
          ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <ProjectFormDialog open={creating} onClose={() => setCreating(false)} />
    </div>
  );
}
