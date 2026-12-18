import { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { FlaskConical, Pause, Play, Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { triggerLabel } from '@/lib/workflow';
import type { TriggerSettings } from '@/lib/automationX';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ActivityEntityTypes, WorkflowStatuses } from '@/lib/codes';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useListParams, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Button } from '@/components/ui/Button';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable, Pagination } from '@/components/ui/DataTable';
import { FilterBar, FilterItem } from '@/components/ui/FilterBar';
import { EnumSelect, Field } from '@/components/ui/form';
import { RecordPicker } from '@/components/shared/pickers';
import { Modal } from '@/components/ui/Modal';
import { Badge, StatusBadge } from '@/components/ui/Badge';

export interface Workflow {
  id: number; code: string; name: string; description?: string | null; triggerEvent: string; versionNo: number; status: string;
  /** The API sends the definition as an object; definitionJson is accepted for older payloads. */
  definition?: unknown; definitionJson?: string | null;
  triggerConfig?: TriggerSettings | null; nextRunAt?: string | null;
  isSystem?: boolean; maxRunsPerEntityPerDay?: number; updatedAt?: string | null; createdAt?: string; rowVersion?: string;
}

export function TestRunDialog({ open, onClose, workflowId }: { open: boolean; onClose: () => void; workflowId: number }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [entityType, setEntityType] = useState('LEAD');
  const [entityId, setEntityId] = useState('');
  useEffect(() => { if (open) setEntityId(''); }, [open]);
  const m = useApiMutation({
    fn: () => api.post<{ execution?: { id: number }; executionId?: number; id?: number }>(`workflows/${workflowId}/test-run`, { entityType, entityId: Number(entityId) }),
    invalidate: [['workflow-executions']],
    success: t('automation.testStarted'),
    onSuccess: (r) => { onClose(); const eid = r?.execution?.id ?? r?.executionId ?? r?.id; if (eid) nav(`/automation/executions/${eid}`); },
  });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('automation.testRun')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={m.isPending} disabled={!(Number(entityId) > 0)} onClick={() => m.mutate()}>{t('automation.testRun')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('automation.testEntityType')}><EnumSelect group="entityType" codes={[...ActivityEntityTypes, 'PAYMENT', 'TASK']} placeholder={false} value={entityType} onChange={(e) => { setEntityType(e.target.value); setEntityId(''); }} /></Field>
        <Field label={t('automation.testEntityId')} required><RecordPicker entityType={entityType} value={entityId ? Number(entityId) : null} onChange={(id) => setEntityId(id ? String(id) : '')} /></Field>
      </div>
    </Modal>
  );
}

export default function WorkflowsPage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const nav = useNavigate();
  const lp = useListParams();
  const list = usePaged<Workflow>('workflows', lp.query);
  const [testing, setTesting] = useState<number | null>(null);
  const status = useApiMutation({ fn: ({ id, a }: { id: number; a: 'activate' | 'pause' }) => api.post(`workflows/${id}/${a}`), invalidate: [['workflows']], success: (_r) => t('common.done') });
  return (
    <div>
      <PageHeader title={t('automation.workflows')} actions={can(P.AutomationManage) && <Button icon={<Plus className="h-4 w-4" />} onClick={() => nav('/automation/workflows/new')}>{t('automation.create')}</Button>} />
      <Card bodyClassName="p-0">
        <FilterBar search={lp.params.search} onSearch={lp.setSearch} onReset={lp.reset}>
          <FilterItem label={t('common.status')}><EnumSelect group="workflowStatus" codes={WorkflowStatuses} placeholder={t('common.all')} value={lp.params.filters.status ?? ''} onChange={(e) => lp.setFilter('status', e.target.value)} /></FilterItem>
        </FilterBar>
        <DataTable<Workflow> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={(w) => nav(`/automation/workflows/${w.id}`)} columns={[
          { key: 'code', header: t('common.code'), render: (w) => <span className="font-mono text-xs">{w.code}</span> },
          { key: 'name', header: t('common.name'), render: (w) => <span className="font-medium">{w.name} {w.isSystem && <Badge tone="info" className="ml-1">{t('automation.system')}</Badge>}</span> },
          { key: 'triggerEvent', header: t('automation.triggerEvent'), render: (w) => <span title={w.triggerEvent} className="text-xs">{triggerLabel({ code: w.triggerEvent, label: w.triggerEvent })}</span> },
          { key: 'versionNo', header: t('automation.version'), align: 'center' },
          { key: 'status', header: t('common.status'), render: (w) => <StatusBadge group="workflowStatus" code={w.status} /> },
          { key: 'updatedAt', header: t('common.updatedAt'), render: (w) => formatDateTime(w.updatedAt ?? w.createdAt) },
          { key: 'actions', header: '', align: 'right', render: (w) => (
            <div className="flex justify-end gap-1" onClick={(e) => e.stopPropagation()}>
              {can(P.AutomationApprove) && w.status !== 'ACTIVE' && w.status !== 'ARCHIVED' && <Button size="sm" variant="ghost" icon={<Play className="h-4 w-4 text-accent-600" />} title={t('automation.activate')} onClick={() => status.mutate({ id: w.id, a: 'activate' })} />}
              {can(P.AutomationApprove) && w.status === 'ACTIVE' && <Button size="sm" variant="ghost" icon={<Pause className="h-4 w-4" />} title={t('automation.pause')} onClick={() => status.mutate({ id: w.id, a: 'pause' })} />}
              {can(P.AutomationManage) && <Button size="sm" variant="ghost" icon={<FlaskConical className="h-4 w-4" />} title={t('automation.testRun')} onClick={() => setTesting(w.id)} />}
              <Link className="px-2 text-xs text-brand-700 hover:underline" to={`/automation/executions?workflowId=${w.id}`}>{t('automation.executions')}</Link>
            </div>
          ) },
        ]} />
        {list.data && <Pagination page={lp.params.page} pageSize={lp.params.pageSize} total={list.data.total} onPage={lp.setPage} onPageSize={lp.setPageSize} />}
      </Card>
      {testing && <TestRunDialog open onClose={() => setTesting(null)} workflowId={testing} />}
    </div>
  );
}
