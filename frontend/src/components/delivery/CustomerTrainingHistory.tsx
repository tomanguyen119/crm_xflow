import { Download } from 'lucide-react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { errorMessage } from '@/lib/errors';
import { formatDateTime } from '@/lib/format';
import { useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { CustomerTraining } from '@/types/meetings';
import { Badge } from '@/components/ui/Badge';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';

/** Customer Success: completed training sessions across all projects of a customer (GET customers/{id}/trainings). */
export function CustomerTrainingHistory({ customerId }: { customerId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const toast = useToast();
  const q = useApiQuery<CustomerTraining[]>(['customers', customerId, 'trainings'], `customers/${customerId}/trainings`);
  return (
    <Card title={t('projectMeetings.trainingHistory')} bodyClassName="p-0" actions={<span className="text-xs text-slate-500">{t('projectMeetings.trainingHistoryHint')}</span>}>
      <DataTable<CustomerTraining> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()}
        empty={<div className="py-6 text-center text-sm text-slate-500">{t('projectMeetings.noTrainings')}</div>} columns={[
          { key: 'startAt', header: t('projectMeetings.time'), render: (x) => <span className="whitespace-nowrap text-xs">{formatDateTime(x.startAt)}</span> },
          { key: 'title', header: t('projectMeetings.meetingTitle'), render: (x) => (
            <div className="max-w-md">
              <div className="font-medium">{x.title}</div>
              {x.minutes && <details className="text-xs text-slate-600"><summary className="cursor-pointer text-brand-700">{t('projectMeetings.trainingContent')}</summary><p className="whitespace-pre-wrap">{x.minutes}</p></details>}
              {x.minutesFileId && (
                <button type="button" className="inline-flex items-center gap-1 text-xs text-brand-700 hover:underline"
                  onClick={() => void api.download(`files/${x.minutesFileId}/download`, x.minutesFileName ?? 'training').catch((e) => toast.error(errorMessage(e)))}>
                  <Download className="h-3.5 w-3.5" />{x.minutesFileName}
                </button>
              )}
            </div>
          ) },
          { key: 'project', header: t('projectMeetings.project'), render: (x) => can(P.ProjectsView)
            ? <Link className="font-mono text-xs text-brand-700 hover:underline" to={`/projects/${x.projectId}?tab=meetings`}>{x.projectCode}</Link>
            : <span className="font-mono text-xs">{x.projectCode}</span> },
          { key: 'trainers', header: t('projectMeetings.trainers'), render: (x) => <span className="text-xs">{x.trainers.map((a) => a.fullName).join(', ') || '—'}</span> },
          { key: 'trainees', header: t('projectMeetings.trainees'), render: (x) => (
            <div className="flex flex-wrap gap-1">
              {x.trainees.map((a) => <Badge key={a.contactId} tone={a.attended ? 'success' : 'neutral'} className={a.attended === false ? 'line-through' : undefined}>{a.fullName}</Badge>)}
              {x.trainees.length > 0 && <span className="text-xs text-slate-500">{t('projectMeetings.attendedCount', { attended: x.trainees.filter((a) => a.attended).length, total: x.trainees.length })}</span>}
            </div>
          ) },
        ]} />
    </Card>
  );
}
