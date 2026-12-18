import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Download, Upload } from 'lucide-react';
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
  const save = useApiMutation({ fn: () => api.post(`${basePath}/data-submissions/${item!.id}/review`, { status, reviewNote: note || null }), invalidate: [[basePath, 'data']], onSuccess: onClose });
  return (
    <Modal open={!!item} onClose={onClose} size="sm" title={`${t('projects.review')} — ${item?.title ?? ''}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('common.status')}><EnumSelect group="dataStatus" codes={DataReviewStatuses} placeholder={false} value={status} onChange={(e) => setStatus(e.target.value)} /></Field>
        <Field label={t('projects.reviewNote')}><Textarea value={note} onChange={(e) => setNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

/** Customer data submissions of a project. `basePath` is `projects/{id}` (staff) or `portal/projects/{id}` (customer). */
export function DataSubmissionsPanel({ projectId, basePath, canUpload, canReview }: { projectId: number; basePath: string; canUpload?: boolean; canReview?: boolean }) {
  const { t } = useTranslation();
  const toast = useToast();
  const label = useEnumLabel();
  const q = useQuery({ queryKey: [basePath, 'data'], queryFn: () => api.get<DataSubmission[]>(`${basePath}/data-submissions`) });
  const [uploading, setUploading] = useState(false);
  const [reviewing, setReviewing] = useState<DataSubmission | null>(null);
  return (
    <div>
      {canUpload && <div className="mb-3 flex justify-end"><Button size="sm" icon={<Upload className="h-4 w-4" />} onClick={() => setUploading(true)}>{t('projects.uploadData')}</Button></div>}
      <DataTable<DataSubmission> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} columns={[
        { key: 'title', header: t('projects.dataTitle'), render: (d) => <div><div className="font-medium">{d.title}</div>{d.note && <div className="text-xs text-slate-500">{d.note}</div>}</div> },
        { key: 'category', header: t('projects.category'), render: (d) => label('dataCategory', d.category) },
        { key: 'file', header: t('projects.file'), render: (d) => (
          <button type="button" className="inline-flex items-center gap-1 text-brand-700 hover:underline" onClick={() => api.download(`files/${d.fileId}/download`, d.fileName).catch((e) => toast.error(errorMessage(e)))}>
            <Download className="h-3.5 w-3.5" />{d.fileName}<span className="text-xs text-slate-400">{formatBytes(d.sizeBytes)}</span>
          </button>
        ) },
        { key: 'submitted', header: t('projects.submittedBy'), render: (d) => <div className="text-xs">{d.submittedByName}<div className="text-slate-500">{formatDateTime(d.submittedAt)}</div></div> },
        { key: 'status', header: t('common.status'), render: (d) => <div><StatusBadge group="dataStatus" code={d.status} />{d.reviewNote && <div className="mt-1 text-xs text-slate-500">{d.reviewNote}</div>}</div> },
        { key: 'actions', header: '', align: 'right', render: (d) => canReview && <Button size="sm" variant="secondary" onClick={() => setReviewing(d)}>{t('projects.review')}</Button> },
      ]} />
      <UploadDialog open={uploading} onClose={() => setUploading(false)} projectId={projectId} basePath={basePath} />
      <ReviewDialog item={reviewing} onClose={() => setReviewing(null)} basePath={basePath} />
    </div>
  );
}
