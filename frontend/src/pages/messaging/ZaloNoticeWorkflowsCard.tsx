import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useApiQuery } from '@/lib/hooks';
import { triggerLabel } from '@/lib/workflow';
import { mappingState, type MappingState, type ZaloNoticeWorkflow } from '@/lib/messagingX';
import { Badge, StatusBadge, type Tone } from '@/components/ui/Badge';
import { Card } from '@/components/ui/Card';
import { ErrorState, LoadingState } from '@/components/ui/states';

const tone: Record<MappingState, Tone> = { ready: 'success', fallback: 'info', unmapped: 'warning', notApproved: 'warning', missingTemplate: 'danger' };

/**
 * Which events send Zalo (ZNS) notices: workflows of the automation engine with a send_zalo step, and whether each step's template is mapped
 * to an approved ZNS template. Notices only go to contacts who opted in (contact reminder preferences / customer portal).
 */
export function ZaloNoticeWorkflowsCard() {
  const { t } = useTranslation();
  const q = useApiQuery<ZaloNoticeWorkflow[]>(['messaging/zalo/notice-workflows'], 'messaging/zalo/notice-workflows');
  return (
    <Card title={t('messagingX.zalo.title')} bodyClassName="p-0">
      <p className="px-4 pt-3 text-xs text-slate-500">{t('messagingX.zalo.hint')}</p>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} /> : (q.data ?? []).length === 0 ? (
        <p className="p-4 text-sm text-slate-500">{t('messagingX.zalo.empty')}</p>
      ) : (
        <div className="overflow-x-auto">
          <table className="min-w-full text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase text-slate-500">
              <tr>
                <th className="px-4 py-2">{t('messagingX.zalo.event')}</th>
                <th className="px-4 py-2">{t('messagingX.zalo.workflow')}</th>
                <th className="px-4 py-2">{t('common.status')}</th>
                <th className="px-4 py-2">{t('messagingX.zalo.templates')}</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {(q.data ?? []).map((w) => (
                <tr key={w.workflowId} data-workflow={w.code}>
                  <td className="px-4 py-2 text-slate-700">{triggerLabel({ code: w.triggerEvent, label: w.triggerLabel ?? w.triggerEvent })}</td>
                  <td className="px-4 py-2">
                    <Link className="text-brand-700 hover:underline" to={`/automation/workflows/${w.workflowId}`}>{w.name}</Link>
                    {w.isSystem && <Badge className="ml-2">{t('messagingX.zalo.system')}</Badge>}
                  </td>
                  <td className="px-4 py-2"><StatusBadge group="workflowStatus" code={w.status} /></td>
                  <td className="px-4 py-2">
                    <ul className="space-y-1">
                      {w.templates.map((tp) => {
                        const st = mappingState(tp);
                        return (
                          <li key={tp.nodeId} className="flex flex-wrap items-center gap-2" data-template={tp.templateCode} data-state={st}>
                            <span className="font-mono text-xs">{tp.templateCode}</span>
                            <Badge tone={tone[st]}>{t(`messagingX.zalo.state.${st}`)}</Badge>
                            {tp.providerTemplateId && <span className="text-xs text-slate-500">ZNS #{tp.providerTemplateId}</span>}
                            {tp.optInKind && <span className="text-xs text-slate-500">{t(`messagingX.zalo.optIn.${tp.optInKind}`, { defaultValue: tp.optInKind })}</span>}
                          </li>
                        );
                      })}
                    </ul>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Card>
  );
}
