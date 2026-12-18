import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { RotateCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import type { ExecutionDetail, RerunResult } from '@/lib/automationX';
import { codeMessage } from '@/lib/errors';
import { useApiMutation } from '@/lib/hooks';
import { Button } from '@/components/ui/Button';
import { Modal, PromptDialog } from '@/components/ui/Modal';

const MAX_REASON = 500;

/** Re-run one failed execution now: a new execution of the workflow's current version, linked to the original. */
export function RerunButton({ executionId, size }: { executionId: number; size?: 'sm' }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [open, setOpen] = useState(false);
  const m = useApiMutation({
    fn: (reason: string) => api.post<ExecutionDetail>(`workflow-executions/${executionId}/rerun`, { reason: reason || null }),
    invalidate: [['workflow-executions']],
    success: (r) => t('automationX.rerun.done', { id: r?.execution?.id }),
    onSuccess: (r) => { setOpen(false); if (r?.execution?.id) nav(`/automation/executions/${r.execution.id}`); },
  });
  return (
    <>
      <Button size={size} variant="secondary" icon={<RotateCw className="h-4 w-4" />} onClick={() => setOpen(true)}>{t('automationX.rerun.action')}</Button>
      <PromptDialog open={open} onClose={() => setOpen(false)} loading={m.isPending} title={t('automationX.rerun.title', { id: executionId })}
        label={t('automationX.rerun.reason')} confirmLabel={t('automationX.rerun.action')} onSubmit={(v) => m.mutate(v.slice(0, MAX_REASON))}>
        <p className="mb-3 text-sm text-slate-600">{t('automationX.rerun.explain')}</p>
      </PromptDialog>
    </>
  );
}

/** Queue a re-run of the selected failed executions (processed by the automation worker); shows the per-execution outcome. */
export function BulkRerunDialog({ open, ids, onClose, onDone }: { open: boolean; ids: number[]; onClose: () => void; onDone: () => void }) {
  const { t } = useTranslation();
  const [results, setResults] = useState<RerunResult[] | null>(null);
  const m = useApiMutation({
    fn: (reason: string) => api.post<RerunResult[]>('workflow-executions/rerun', { executionIds: ids, reason: reason || null }),
    invalidate: [['workflow-executions']],
    success: (r) => t('automationX.rerun.bulkDone', { count: (r ?? []).filter((x) => x.newExecutionId).length }),
    onSuccess: (r) => { setResults(r ?? []); onDone(); },
  });
  const close = () => { setResults(null); onClose(); };
  if (results) {
    const failed = results.filter((r) => !r.newExecutionId);
    return (
      <Modal open={open} onClose={close} title={t('automationX.rerun.bulkResult')} footer={<Button onClick={close}>{t('common.close')}</Button>}>
        <p className="mb-2 text-sm text-slate-700" data-testid="rerun-summary">{t('automationX.rerun.bulkSummary', { queued: results.length - failed.length, skipped: failed.length })}</p>
        {failed.length > 0 && (
          <ul className="ml-5 list-disc text-sm text-slate-700">
            {failed.map((r) => <li key={r.executionId}>#{r.executionId}: {codeMessage(r.errorCode) ?? r.error}</li>)}
          </ul>
        )}
      </Modal>
    );
  }
  return (
    <PromptDialog open={open} onClose={close} loading={m.isPending} title={t('automationX.rerun.bulkTitle', { count: ids.length })}
      label={t('automationX.rerun.reason')} confirmLabel={t('automationX.rerun.action')} onSubmit={(v) => m.mutate(v.slice(0, MAX_REASON))}>
      <p className="mb-3 text-sm text-slate-600">{t('automationX.rerun.bulkExplain')}</p>
    </PromptDialog>
  );
}
