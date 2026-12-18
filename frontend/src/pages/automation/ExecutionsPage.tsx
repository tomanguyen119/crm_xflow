import { useState } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { RotateCw, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ExecutionStatuses } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Select } from '@/components/ui/form';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { QueryView } from '@/components/ui/states';
import { JsonView } from '@/components/shared/JsonView';
import { Checkbox } from '@/components/ui/form';
import { canRerun, type ExecutionDetail, type ExecutionRow as Execution } from '@/lib/automationX';
import { ExecutionFilterItems, ExecutionResultsCard, OriginBadge } from '@/components/automation/ExecutionExtras';
import { BulkRerunDialog, RerunButton } from '@/components/automation/RerunDialogs';
import type { Workflow } from './WorkflowsPage';

export default function ExecutionsPage() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [sp] = useSearchParams();
  const lp = useListParams({ filters: sp.get('workflowId') ? { workflowId: sp.get('workflowId')! } : {} });
  const list = usePaged<Execution>('workflow-executions', lp.query);
  const wfs = usePaged<Workflow>('workflows', { pageSize: 200 });
  const f = lp.params.filters;
  const { can } = useAuth();
  const manage = can(P.AutomationManage);
  const [selected, setSelected] = useState<number[]>([]);
  const [bulk, setBulk] = useState(false);
  const rerunnable = (list.data?.items ?? []).filter(canRerun);
  const toggle = (id: number, on: boolean) => setSelected((s) => (on ? [...new Set([...s, id])] : s.filter((x) => x !== id)));
  return (
    <div>
      <PageHeader title={t('automation.executions')}
        actions={manage && selected.length > 0 && <Button icon={<RotateCw className="h-4 w-4" />} onClick={() => setBulk(true)}>{t('automationX.rerun.bulkAction', { count: selected.length })}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('automation.workflow')} className="w-56">
            <Select value={f.workflowId ?? ''} onChange={(e) => lp.setFilter('workflowId', e.target.value)}>
              <option value="">{t('common.all')}</option>
              {(wfs.data?.items ?? []).map((w) => <option key={w.id} value={w.id}>{w.name}</option>)}
            </Select>
          </FilterItem>
          <FilterItem label={t('common.status')}><EnumSelect group="executionStatus" codes={ExecutionStatuses} placeholder={t('common.all')} value={f.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
          <ExecutionFilterItems filters={f} setFilter={lp.setFilter} />
        </FilterBar>
        <DataTable<Execution> rows={list.data?.items} loading={list.isLoading} fetching={list.isFetching} error={list.error} onRetry={() => void list.refetch()} onRowClick={(x) => nav(`/automation/executions/${x.id}`)} columns={[
          ...(manage ? [{ key: 'select', header: <Checkbox label="" aria-label={t('automationX.rerun.selectAll')} checked={rerunnable.length > 0 && rerunnable.every((x) => selected.includes(x.id))}
            disabled={rerunnable.length === 0} onChange={(e) => setSelected(e.target.checked ? [...new Set([...selected, ...rerunnable.map((x) => x.id)])] : selected.filter((id) => !rerunnable.some((x) => x.id === id)))} />,
          render: (x: Execution) => canRerun(x) && <span onClick={(e) => e.stopPropagation()}><Checkbox label="" aria-label={`#${x.id}`} checked={selected.includes(x.id)} onChange={(e) => toggle(x.id, e.target.checked)} /></span> }] : []),
          { key: 'id', header: '#' },
          { key: 'workflow', header: t('automation.workflow'), render: (x) => `${x.workflowName ?? `#${x.workflowId}`} v${x.versionNo}` },
          { key: 'entity', header: t('automation.entity'), render: (x) => `${x.entityType} #${x.entityId}` },
          { key: 'status', header: t('common.status'), render: (x) => <span className="flex gap-1"><StatusBadge group="executionStatus" code={x.status} /><OriginBadge x={x} /></span> },
          { key: 'stepCount', header: t('automation.steps'), align: 'right' },
          { key: 'startedAt', header: t('automation.startedAt'), render: (x) => formatDateTime(x.startedAt) },
          { key: 'finishedAt', header: t('automation.finishedAt'), render: (x) => formatDateTime(x.finishedAt) },
          { key: 'error', header: t('integration.errorMessage'), render: (x) => <span className="line-clamp-1 text-red-700">{x.error}</span> },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      <BulkRerunDialog open={bulk} ids={selected} onClose={() => setBulk(false)} onDone={() => setSelected([])} />
    </div>
  );
}

export function ExecutionDetailPage() {
  const { id } = useParams();
  const eid = Number(id);
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<ExecutionDetail>(['workflow-executions', eid], `workflow-executions/${eid}`);
  const cancel = useApiMutation({ fn: () => api.post(`workflow-executions/${eid}/cancel`), invalidate: [['workflow-executions']] });
  return (
    <QueryView query={q}>
      {(d) => { const x = d.execution; return (
        <div>
          <PageHeader backTo="/automation/executions" title={<span className="flex items-center gap-2">{t('automation.execution')} #{x.id}<StatusBadge group="executionStatus" code={x.status} /></span>}
            subtitle={`${x.workflowName ?? `#${x.workflowId}`} v${x.versionNo}`}
            actions={<>{can(P.AutomationManage) && canRerun(x) && <RerunButton executionId={x.id} />}{can(P.AutomationManage) && (x.status === 'RUNNING' || x.status === 'WAITING') && <Button variant="danger" icon={<XCircle className="h-4 w-4" />} loading={cancel.isPending} onClick={() => cancel.mutate()}>{t('automation.cancelExecution')}</Button>}</>} />
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <Card title={t('common.details')}>
              <InfoGrid cols={1} items={[
                { label: t('automation.entity'), value: `${x.entityType} #${x.entityId}` },
                { label: t('automation.triggerEvent'), value: x.triggerEvent && <span className="flex items-center gap-1"><code className="text-xs">{x.triggerEvent}</code><OriginBadge x={x} /></span> },
                { label: t('automation.currentNode'), value: x.currentNodeId },
                { label: t('automation.steps'), value: x.stepCount },
                { label: t('automation.startedAt'), value: formatDateTime(x.startedAt) },
                { label: t('automation.finishedAt'), value: formatDateTime(x.finishedAt) },
                { label: t('automation.resumeAt'), value: formatDateTime(x.resumeAt) },
                { label: t('integration.errorMessage'), value: x.error && <span className="text-red-700">{x.error}</span> },
              ]} />
            </Card>
            <Card title={t('automation.logs')} className="xl:col-span-2" bodyClassName="p-0">
              <DataTable rows={d.logs} columns={[
                { key: 'createdAt', header: t('common.date'), render: (l) => formatDateTime(l.createdAt) },
                { key: 'nodeId', header: t('automation.node'), render: (l) => <code className="text-xs">{l.nodeId}</code> },
                { key: 'nodeType', header: t('common.type'), render: (l) => t(`enums.nodeType.${l.nodeType}` as 'enums.nodeType.end', { defaultValue: l.nodeType }) },
                { key: 'status', header: t('common.status'), render: (l) => <Badge tone={/fail|error/i.test(l.status) ? 'danger' : 'neutral'}>{l.status}</Badge> },
                { key: 'message', header: t('automation.message') },
              ]} />
            </Card>
          </div>
          <ExecutionResultsCard execution={x} results={d.results} reruns={d.reruns} />
          <Card className="mt-4" title={t('automation.context')}><JsonView value={d.context} /></Card>
        </div>
      ); }}
    </QueryView>
  );
}
