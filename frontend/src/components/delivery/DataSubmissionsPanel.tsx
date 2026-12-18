import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Download, History, RotateCcw, Upload } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { DataCategories, DataReviewStatuses } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { formatBytes, formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { useToast } from '@/lib/toast';
import type { DataSubmission } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';
import { DataSubmissionHistoryDialog, ResubmitDialog } from './DataSubmissionVersions';

/** Uploads a file attached to a project (POST /files, entityType=PROJECT) and returns its id. */
export async function uploadProjectFile(projectId: number, file: File, category?: string): Promise<number> {
  const fd = new FormData();
  fd.append('file', file);
  fd.append('entityType', 'PROJECT');
  fd.append('entityId', String(projectId));
  if (category) fd.append('category', category);
  const res = await api.post<{ id: number }>('files', fd);
  return res.id;
}

function UploadDialog({ open, onClose, projectId, basePath }: { open: boolean; onClose: () => void; projectId: number; basePath: string }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ category: 'EMPLOYEES', title: '', note: '' });
  const [file, setFile] = useState<File | null>(null);
  const [touched, setTouched] = useState(false);
  const save = useApiMutation({
    fn: async () => {
      const fileId = await uploadProjectFile(projectId, file!, v.category);
      return api.post(`${basePath}/data-submissions`, { fileId, category: v.category, title: v.title.trim(), note: v.note || null });
    },
    invalidate: [[basePath, 'data']],
    onSuccess: () => { setV({ category: 'EMPLOYEES', title: '', note: '' }); setFile(null); setTouched(false); onClose(); },
  });
  const invalid = !file || !v.title.trim();
  return (
    <Modal open={open} onClose={onClose} title={t('projects.uploadData')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.upload')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('projects.category')} required><EnumSelect group="dataCategory" codes={DataCategories} placeholder={false} value={v.category} onChange={(e) => setV({ ...v, category: e.target.value })} /></Field>
        <Field label={t('projects.dataTitle')} required error={touched && !v.title.trim() ? t('validation.required') : undefined}><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('projects.file')} required error={touched && !file ? t('validation.required') : undefined}>
          <input type="file" data-testid="data-file" className="block w-full text-sm" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </Field>
        <Field label={t('common.note')}><Textarea value={v.note} onChange={(e) => setV({ ...v, note: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

function ReviewDialog({ item, onClose, basePath }: { item: DataSubmission | null; onClose: () => void; basePath: string }) {
  const { t } = useTranslation();
  const [status, setStatus] = useState('VALID');
  const [note, setNote] = useState('');
  const [internalNote, setInternalNote] = useState('');
  const [touched, setTouched] = useState(false);
  const close = () => { setStatus('VALID'); setNote(''); setInternalNote(''); setTouched(false); onClose(); };
  const save = useApiMutation({
    fn: () => api.post(`${basePath}/data-submissions/${item!.id}/review`, { status, reviewNote: note.trim() || null, internalNote: internalNote.trim() || null }),
    invalidate: [[basePath, 'data']], onSuccess: close,
  });
  const needsReason = (status === 'NEEDS_INFO' || status === 'REJECTED') && !note.trim();
  return (
    <Modal open={!!item} onClose={close} size="sm" title={`${t('projects.review')} — ${item?.title ?? ''} (${t('dataCenter.versionShort', { n: item?.versionNo ?? 1 })})`}
      footer={<><Button variant="secondary" onClick={close}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!needsReason) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('common.status')}><EnumSelect group="dataStatus" codes={DataReviewStatuses} placeholder={false} value={status} onChange={(e) => setStatus(e.target.value)} /></Field>
        <Field label={t('dataCenter.reviewReason')} required={status === 'NEEDS_INFO' || status === 'REJECTED'} error={touched && needsReason ? t('dataCenter.reviewNoteRequired') : undefined}>
          <Textarea value={note} onChange={(e) => setNote(e.target.value)} />
        </Field>
        <Field label={t('dataCenter.internalNote')}><Textarea value={internalNote} onChange={(e) => setInternalNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

/**
 * Customer data submissions of a project (latest version of each; history dialog shows every version and action).
 * `basePath` is `projects/{id}` (staff) or `portal/projects/{id}` (customer). `canResubmit`: portal users may send corrected versions.
 */
export function DataSubmissionsPanel({ projectId, basePath, canUpload, canReview, canResubmit }: {
  projectId: number; basePath: string; canUpload?: boolean; canReview?: boolean; canResubmit?: boolean;
}) {
  const { t } = useTranslation();
  const toast = useToast();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: [basePath, 'data'], queryFn: () => api.get<DataSubmission[]>(`${basePath}/data-submissions`) });
  const [uploading, setUploading] = useState(false);
  const [reviewing, setReviewing] = useState<DataSubmission | null>(null);
  const [historyOf, setHistoryOf] = useState<DataSubmission | null>(null);
  const [resubmitting, setResubmitting] = useState<DataSubmission | null>(null);
  return (
    <div>
      {canUpload && <div className="mb-3 flex justify-end"><Button size="sm" icon={<Upload className="h-4 w-4" />} onClick={() => setUploading(true)}>{t('projects.uploadData')}</Button></div>}
      <DataTable<DataSubmission> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} columns={[
        { key: 'title', header: t('projects.dataTitle'), render: (d) => (
          <div>
            <div className="flex items-center gap-2 font-medium">{d.title}
              <span className="rounded bg-slate-100 px-1.5 py-0.5 font-mono text-xs font-normal" title={t('dataCenter.version')}>{t('dataCenter.versionShort', { n: d.versionNo })}</span>
            </div>
            {d.note && <div className="text-xs text-slate-500">{d.note}</div>}
            {d.versionCount > 1 && <div className="text-xs text-slate-400">{t('dataCenter.versionsCount', { count: d.versionCount })}</div>}
          </div>
        ) },
        { key: 'category', header: t('projects.category'), render: (d) => label('dataCategory', d.category) },
        { key: 'file', header: t('projects.file'), render: (d) => (
          <button type="button" className="inline-flex items-center gap-1 text-brand-700 hover:underline" onClick={() => api.download(`files/${d.fileId}/download`, d.fileName).catch((e) => toast.error(errorMessage(e)))}>
            <Download className="h-3.5 w-3.5" />{d.fileName}<span className="text-xs text-slate-400">{formatBytes(d.sizeBytes)}</span>
          </button>
        ) },
        { key: 'submitted', header: t('projects.submittedBy'), render: (d) => <div className="text-xs">{d.submittedByName}<div className="text-slate-500">{formatDateTime(d.submittedAt)}</div></div> },
        { key: 'status', header: t('common.status'), render: (d) => <div><StatusBadge group="dataStatus" code={d.status} />{d.reviewNote && <div className="mt-1 text-xs text-slate-500">{d.reviewNote}</div>}</div> },
        { key: 'actions', header: '', align: 'right', render: (d) => (
          <div className="flex justify-end gap-1">
            <Button size="sm" variant="ghost" icon={<History className="h-4 w-4" />} onClick={() => setHistoryOf(d)}>{t('dataCenter.history')}</Button>
            {canResubmit && d.canResubmit && <Button size="sm" icon={<RotateCcw className="h-4 w-4" />} onClick={() => setResubmitting(d)}>{t('dataCenter.resubmit')}</Button>}
            {canReview && <Button size="sm" variant="secondary" onClick={() => setReviewing(d)}>{t('projects.review')}</Button>}
          </div>
        ) },
      ]} />
      <UploadDialog open={uploading} onClose={() => setUploading(false)} projectId={projectId} basePath={basePath} />
      <ReviewDialog item={reviewing} onClose={() => setReviewing(null)} basePath={basePath} />
      <DataSubmissionHistoryDialog item={historyOf} onClose={() => setHistoryOf(null)} basePath={basePath} />
      <ResubmitDialog item={resubmitting} onClose={() => setResubmitting(null)} basePath={basePath} upload={(file, category) => uploadProjectFile(projectId, file, category)} />
    </div>
  );
}
