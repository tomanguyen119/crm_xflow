import { useEffect, useMemo, useState } from 'react';
import { History, RotateCcw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { versionSnapshot, type WorkflowVersion } from '@/lib/automationX';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Select } from '@/components/ui/form';
import { ConfirmDialog } from '@/components/ui/Modal';
import { JsonDiffView } from './JsonDiffView';

/**
 * Version history of a workflow: every publish is an immutable version. Compare any two side by side and roll back
 * (which publishes a copy of the old version as a new version; history is never rewritten).
 */
export function WorkflowVersionsPanel({ workflow }: { workflow: { id: number; versionNo: number; rowVersion?: string; status: string } }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<WorkflowVersion[]>(['workflows', workflow.id, 'versions'], `workflows/${workflow.id}/versions`);
  const versions = useMemo(() => q.data ?? [], [q.data]);
  const [left, setLeft] = useState<number | null>(null);
  const [right, setRight] = useState<number | null>(null);
  const [rollbackTo, setRollbackTo] = useState<WorkflowVersion | null>(null);

  // default comparison: previous version ↔ current one
  useEffect(() => {
    if (!versions.length) return;
    const current = versions.find((v) => v.isCurrent) ?? versions[0];
    setRight((r) => (r && versions.some((v) => v.versionNo === r) ? r : current.versionNo));
    setLeft((l) => (l && versions.some((v) => v.versionNo === l) ? l : versions.find((v) => v.versionNo < current.versionNo)?.versionNo ?? current.versionNo));
  }, [versions]);

  const rollback = useApiMutation({
    fn: (v: WorkflowVersion) => api.post(`workflows/${workflow.id}/versions/${v.versionNo}/rollback`, { rowVersion: workflow.rowVersion }),
    invalidate: [['workflows']],
    success: () => t('automationX.versions.rolledBack', { version: rollbackTo?.versionNo }),
    onSuccess: () => setRollbackTo(null),
  });

  const lv = versions.find((v) => v.versionNo === left);
  const rv = versions.find((v) => v.versionNo === right);
  const label = (v: WorkflowVersion) => `v${v.versionNo}${v.isCurrent ? ` (${t('automationX.versions.current')})` : ''}`;
  return (
    <Card className="mt-3" title={<span className="flex items-center gap-1.5"><History className="h-4 w-4" />{t('automationX.versions.title')}</span>} bodyClassName="p-0">
      <DataTable<WorkflowVersion> rows={versions} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(v) => v.versionNo} columns={[
        { key: 'versionNo', header: t('automation.version'), render: (v) => <span className="flex items-center gap-1 font-medium">v{v.versionNo}{v.isCurrent && <Badge tone="brand">{t('automationX.versions.current')}</Badge>}</span> },
        { key: 'name', header: t('common.name'), render: (v) => v.name ?? '—' },
        { key: 'createdAt', header: t('automationX.versions.savedAt'), render: (v) => <span>{formatDateTime(v.createdAt)}<span className="block text-[11px] text-slate-500">{v.createdByName}</span></span> },
        { key: 'publishedAt', header: t('automationX.versions.publishedAt'), render: (v) => v.publishedAt
          ? <span>{formatDateTime(v.publishedAt)}<span className="block text-[11px] text-slate-500">{v.publishedByName}</span></span>
          : <Badge tone="neutral">{t('automationX.versions.draft')}</Badge> },
        { key: 'rolledBack', header: '', render: (v) => v.rolledBackFromVersionNo ? <Badge tone="warning">{t('automationX.versions.rollbackOf', { version: v.rolledBackFromVersionNo })}</Badge> : null },
        { key: 'actions', header: '', align: 'right', render: (v) => can(P.AutomationApprove) && !v.isCurrent && workflow.status !== 'ARCHIVED' && (
          <Button size="sm" variant="ghost" icon={<RotateCcw className="h-4 w-4" />} onClick={() => setRollbackTo(v)}>{t('automationX.versions.rollback')}</Button>
        ) },
      ]} />
      {versions.length > 1 && lv && rv && (
        <div className="border-t border-slate-100 p-3">
          <div className="mb-2 flex flex-wrap items-end gap-3">
            <Field label={t('automationX.versions.compareLeft')}>
              <Select name="diffLeft" value={left ?? ''} onChange={(e) => setLeft(Number(e.target.value))}>{versions.map((v) => <option key={v.versionNo} value={v.versionNo}>{label(v)}</option>)}</Select>
            </Field>
            <Field label={t('automationX.versions.compareRight')}>
              <Select name="diffRight" value={right ?? ''} onChange={(e) => setRight(Number(e.target.value))}>{versions.map((v) => <option key={v.versionNo} value={v.versionNo}>{label(v)}</option>)}</Select>
            </Field>
          </div>
          <JsonDiffView left={versionSnapshot(lv)} right={versionSnapshot(rv)} leftTitle={label(lv)} rightTitle={label(rv)} />
        </div>
      )}
      <ConfirmDialog open={!!rollbackTo} onClose={() => setRollbackTo(null)} loading={rollback.isPending} onConfirm={() => rollbackTo && rollback.mutate(rollbackTo)}
        title={t('automationX.versions.rollbackTitle', { version: rollbackTo?.versionNo })}
        message={t('automationX.versions.rollbackConfirm', { version: rollbackTo?.versionNo, next: Math.max(0, ...versions.map((v) => v.versionNo)) + 1 })}
        confirmLabel={t('automationX.versions.rollback')} />
    </Card>
  );
}
