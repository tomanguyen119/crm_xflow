import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Download } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { useToast } from '@/lib/toast';
import type { DataSubmission, DataSubmissionHistory } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';

function FileLink({ fileId, fileName, sizeBytes }: { fileId: number; fileName: string; sizeBytes?: number }) {
  const toast = useToast();
  return (
    <button type="button" className="inline-flex items-center gap-1 text-brand-700 hover:underline"
      onClick={() => api.download(`files/${fileId}/download`, fileName).catch((e) => toast.error(errorMessage(e)))}>
      <Download className="h-3.5 w-3.5" />{fileName}{sizeBytes != null && <span className="text-xs text-slate-400">{formatBytes(sizeBytes)}</span>}
    </button>
  );
}

/**
 * Version chain (newest first, every file downloadable, older versions read-only) and action timeline of one data submission.
 * `basePath` is `projects/{id}` (staff: internal notes shown) or `portal/projects/{id}` (customer: the API never returns internal notes).
 */
export function DataSubmissionHistoryDialog({ item, onClose, basePath }: { item: DataSubmission | null; onClose: () => void; basePath: string }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const q = useQuery({
    queryKey: [basePath, 'data', item?.id, 'history'],
    queryFn: () => api.get<DataSubmissionHistory>(`${basePath}/data-submissions/${item!.id}/history`),
    enabled: !!item,
  });
  const d = q.data;
  return (
    <Modal open={!!item} onClose={onClose} size="lg" title={t('dataCenter.historyTitle', { title: item?.title ?? '' })}
      footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      {q.isLoading && <div className="text-sm text-slate-500">{t('common.loading')}</div>}
      {q.error && <div className="text-sm text-red-600">{errorMessage(q.error)}</div>}
      {d && (
        <div className="space-y-5" data-testid="data-history">
          <section>
            <h3 className="mb-2 text-sm font-semibold">{t('dataCenter.versions')}</h3>
            <ul className="divide-y rounded-lg border">
              {d.versions.map((v) => (
                <li key={v.id} className="flex flex-wrap items-start justify-between gap-2 p-3" data-testid={`data-version-${v.versionNo}`}>
                  <div className="min-w-0">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="rounded bg-slate-100 px-1.5 py-0.5 font-mono text-xs">{t('dataCenter.versionShort', { n: v.versionNo })}</span>
                      <span className="font-medium">{v.title}</span>
                      {v.supersededById ? <span className="text-xs text-slate-500">{t('dataCenter.superseded')} · {t('dataCenter.readOnly')}</span>
                        : <span className="text-xs font-medium text-emerald-700">{t('dataCenter.latest')}</span>}
                    </div>
                    <div className="mt-1 text-xs"><FileLink fileId={v.fileId} fileName={v.fileName} sizeBytes={v.sizeBytes} /></div>
                    <div className="mt-1 text-xs text-slate-500">{v.submittedByName} · {formatDateTime(v.submittedAt)}</div>
                    {v.note && <div className="mt-1 text-xs text-slate-600">{v.note}</div>}
                  </div>
                  <div className="text-right">
                    <StatusBadge group="dataStatus" code={v.status} />
                    {v.reviewNote && <div className="mt-1 max-w-xs text-xs text-slate-500">{v.reviewNote}</div>}
                  </div>
                </li>
              ))}
            </ul>
          </section>
          <section>
            <h3 className="mb-2 text-sm font-semibold">{t('dataCenter.timeline')}</h3>
            {d.history.length === 0 ? <div className="text-sm text-slate-500">{t('dataCenter.noHistory')}</div> : (
              <ol className="relative space-y-3 border-l border-slate-200 pl-4">
                {d.history.map((h) => (
                  <li key={h.id} className="relative" data-testid="data-action">
                    <span className="absolute -left-[21px] top-1.5 h-2.5 w-2.5 rounded-full bg-brand-600" />
                    <div className="flex flex-wrap items-center gap-2 text-sm">
                      <span className="font-medium">{t(`dataCenter.actions.${h.action}`)}</span>
                      <span className="rounded bg-slate-100 px-1.5 py-0.5 font-mono text-xs">{t('dataCenter.versionShort', { n: h.versionNo })}</span>
                      {h.action === 'REVIEWED' && <><span className="text-xs text-slate-500">{h.fromStatus ? label('dataStatus', h.fromStatus) : ''} →</span><StatusBadge group="dataStatus" code={h.toStatus} /></>}
                    </div>
                    <div className="text-xs text-slate-500">
                      {h.actorName} ({h.actorType === 'CUSTOMER' ? t('dataCenter.customer') : t('dataCenter.staff')}) · {formatDateTime(h.createdAt)}
                    </div>
                    {h.fileId && h.fileName && <div className="mt-0.5 text-xs"><FileLink fileId={h.fileId} fileName={h.fileName} /></div>}
                    {h.note && <div className="mt-1 whitespace-pre-wrap text-sm text-slate-700">{h.note}</div>}
                    {h.internalNote && (
                      <div className="mt-1 whitespace-pre-wrap rounded bg-amber-50 px-2 py-1 text-xs text-amber-800" data-testid="data-internal-note">
                        {t('dataCenter.internalNote')}: {h.internalNote}
                      </div>
                    )}
                  </li>
                ))}
              </ol>
            )}
          </section>
        </div>
      )}
    </Modal>
  );
}

/** Portal: sends a corrected file as the next version of a submission that needs correction. `upload` stores the file on the project and returns its id. */
export function ResubmitDialog({ item, onClose, basePath, upload }: {
  item: DataSubmission | null; onClose: () => void; basePath: string; upload: (file: File, category: string) => Promise<number>;
}) {
  const { t } = useTranslation();
  const [file, setFile] = useState<File | null>(null);
  const [title, setTitle] = useState('');
  const [note, setNote] = useState('');
  const [touched, setTouched] = useState(false);
  const reset = () => { setFile(null); setTitle(''); setNote(''); setTouched(false); };
  const close = () => { reset(); onClose(); };
  const save = useApiMutation({
    fn: async () => {
      const fileId = await upload(file!, item!.category);
      return api.post(`${basePath}/data-submissions/${item!.id}/resubmit`, { fileId, title: title.trim() || null, note: note.trim() || null });
    },
    invalidate: [[basePath, 'data']],
    onSuccess: close,
  });
  return (
    <Modal open={!!item} onClose={close} title={t('dataCenter.resubmitTitle', { title: item?.title ?? '' })}
      footer={<><Button variant="secondary" onClick={close}>{t('common.cancel')}</Button>
        <Button loading={save.isPending} onClick={() => { setTouched(true); if (file) save.mutate(); }}>{t('dataCenter.resubmit')}</Button></>}>
      <div className="space-y-3">
        {item && <p className="text-sm text-slate-600">{t('dataCenter.resubmitHint', { n: item.versionNo + 1 })}</p>}
        {item?.reviewNote && <div className="rounded bg-amber-50 px-3 py-2 text-sm text-amber-800">{item.reviewNote}</div>}
        <Field label={t('dataCenter.correctedFile')} required error={touched && !file ? t('validation.required') : undefined}>
          <input type="file" data-testid="resubmit-file" className="block w-full text-sm" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </Field>
        <Field label={t('projects.dataTitle')}><Input value={title} placeholder={item?.title} onChange={(e) => setTitle(e.target.value)} /></Field>
        <Field label={t('dataCenter.correctionNote')}><Textarea value={note} onChange={(e) => setNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}
