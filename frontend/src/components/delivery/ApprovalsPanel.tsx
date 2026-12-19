import { useState } from 'react';
import { Check, Download, Plus, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ApprovalTypes } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { useToast } from '@/lib/toast';
import type { ProjectApproval, ProjectTask } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { StatusBadge } from '@/components/ui/Badge';
import { EmptyState } from '@/components/ui/states';
import { ApprovalDocumentPicker, ApprovalExtraActions, approvalFileLabel, uploadApprovalFile } from './ApprovalExtras';

function RequestDialog({ open, onClose, projectId, tasks, invalidate }: { open: boolean; onClose: () => void; projectId: number; tasks: ProjectTask[]; invalidate: unknown[][] }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ approvalType: 'ACCEPTANCE', title: '', content: '', taskId: '' });
  const [file, setFile] = useState<File | null>(null);
  const [source, setSource] = useState<'none' | 'document' | 'upload'>('document');
  const [docFileId, setDocFileId] = useState<number | null>(null);
  const save = useApiMutation({
    fn: async () => {
      const fileId = source === 'upload' && file ? await uploadApprovalFile(projectId, file) : source === 'document' ? docFileId : null;
      return api.post(`projects/${projectId}/approvals`, { approvalType: v.approvalType, title: v.title.trim(), content: v.content || null, taskId: v.taskId ? Number(v.taskId) : null, fileId });
    },
    invalidate,
    onSuccess: () => { setV({ approvalType: 'ACCEPTANCE', title: '', content: '', taskId: '' }); setFile(null); setDocFileId(null); onClose(); },
  });
  return (
    <Modal open={open} onClose={onClose} title={t('projects.requestApproval')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!v.title.trim() || (source === 'document' && !docFileId) || (source === 'upload' && !file)} loading={save.isPending} onClick={() => save.mutate()}>{t('common.submit')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('projects.approvalType')} required><EnumSelect group="approvalType" codes={ApprovalTypes} placeholder={false} value={v.approvalType} onChange={(e) => setV({ ...v, approvalType: e.target.value })} /></Field>
        <Field label={t('projects.relatedTask')}>
          <Select value={v.taskId} onChange={(e) => setV({ ...v, taskId: e.target.value })}><option value="">—</option>{tasks.map((x) => <option key={x.id} value={x.id}>{x.wbsCode ? `${x.wbsCode} ` : ''}{x.title}</option>)}</Select>
        </Field>
        <Field label={t('projects.approvalTitle')} required className="sm:col-span-2"><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('projects.content')} className="sm:col-span-2"><Textarea rows={4} value={v.content} onChange={(e) => setV({ ...v, content: e.target.value })} /></Field>
        <Field label={t('deliveryX.approval.fileSource')} className="sm:col-span-2">
          <Select value={source} onChange={(e) => setSource(e.target.value as typeof source)}>
            <option value="document">{t('deliveryX.approval.fromDocuments')}</option>
            <option value="upload">{t('deliveryX.approval.uploadNew')}</option>
            <option value="none">{t('deliveryX.approval.noFile')}</option>
          </Select>
        </Field>
        {source === 'document' && open && <div className="sm:col-span-2"><ApprovalDocumentPicker projectId={projectId} value={docFileId} onChange={setDocFileId} /></div>}
        {source === 'upload' && <Field label={t('projects.file')} className="sm:col-span-2"><input type="file" className="block w-full text-sm" onChange={(e) => setFile(e.target.files?.[0] ?? null)} /></Field>}
      </div>
    </Modal>
  );
}

function RespondDialog({ approval, approve, onClose, basePath, invalidate }: { approval: ProjectApproval | null; approve: boolean; onClose: () => void; basePath: string; invalidate: unknown[][] }) {
  const { t } = useTranslation();
  const [note, setNote] = useState('');
  const [touched, setTouched] = useState(false);
  const save = useApiMutation({ fn: () => api.post(`${basePath}/approvals/${approval!.id}/respond`, { approve, note: note || null }), invalidate, onSuccess: () => { setNote(''); setTouched(false); onClose(); } });
  const invalid = !approve && !note.trim();
  return (
    <Modal open={!!approval} onClose={onClose} size="sm" title={`${approve ? t('projects.approve') : t('projects.reject')} — ${approval?.title ?? ''}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button variant={approve ? 'primary' : 'danger'} loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{approve ? t('projects.approve') : t('projects.reject')}</Button></>}>
      <div className="space-y-3">
        {approval?.content && <div className="whitespace-pre-wrap rounded bg-slate-50 p-3 text-sm text-slate-700">{approval.content}</div>}
        <Field label={t('projects.responseNote')} required={!approve} error={touched && invalid ? t('projects.rejectNoteRequired') : undefined}><Textarea value={note} onChange={(e) => setNote(e.target.value)} /></Field>
        <p className="text-xs text-slate-500">{t('projects.approvalRecorded')}</p>
      </div>
    </Modal>
  );
}

/** Approval requests of a project. Staff (`mode="staff"`) request/cancel; customers (`mode="portal"`) approve or reject. */
export function ApprovalsPanel({ approvals, mode, projectId, tasks = [], canManage, canRespond, invalidate }: {
  approvals: ProjectApproval[]; mode: 'staff' | 'portal'; projectId: number; tasks?: ProjectTask[]; canManage?: boolean; canRespond?: boolean; invalidate: unknown[][];
}) {
  const { t } = useTranslation();
  const toast = useToast();
  const label = useEnumLabel();
  const [requesting, setRequesting] = useState(false);
  const [cancelling, setCancelling] = useState<ProjectApproval | null>(null);
  const [responding, setResponding] = useState<{ a: ProjectApproval; approve: boolean } | null>(null);
  const cancel = useApiMutation({ fn: (id: number) => api.post(`projects/${projectId}/approvals/${id}/cancel`), invalidate, onSuccess: () => setCancelling(null) });
  const basePath = mode === 'portal' ? `portal/projects/${projectId}` : `projects/${projectId}`;
  return (
    <div>
      {mode === 'staff' && canManage && <div className="mb-3 flex justify-end"><Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setRequesting(true)}>{t('projects.requestApproval')}</Button></div>}
      {approvals.length === 0 ? <EmptyState /> : (
        <ul className="space-y-2" data-testid="approvals">
          {approvals.map((a) => (
            <li key={a.id} className="rounded-lg border border-slate-200 p-3">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium text-slate-900">{a.title}</span>
                <span className="text-xs text-slate-500">{label('approvalType', a.approvalType)}</span>
                <StatusBadge group="approvalStatus" code={a.status} />
                {a.fileId && approvalFileLabel(a) && <span className="text-xs text-slate-600" data-testid="approval-file">{approvalFileLabel(a)}</span>}
                <div className="ml-auto flex flex-wrap gap-1">
                  {a.fileId && <Button size="sm" variant="ghost" icon={<Download className="h-4 w-4" />} onClick={() => api.download(`files/${a.fileId}/download`, a.fileName ?? `${a.title}`).catch((e) => toast.error(errorMessage(e)))}>{t('common.download')}</Button>}
                  <ApprovalExtraActions mode={mode} projectId={projectId} approval={a} approvals={approvals} canManage={canManage} invalidate={invalidate} />
                  {a.status === 'PENDING' && mode === 'portal' && canRespond && (
                    <>
                      <Button size="sm" icon={<Check className="h-4 w-4" />} onClick={() => setResponding({ a, approve: true })}>{t('projects.approve')}</Button>
                      <Button size="sm" variant="danger" icon={<X className="h-4 w-4" />} onClick={() => setResponding({ a, approve: false })}>{t('projects.reject')}</Button>
                    </>
                  )}
                  {a.status === 'PENDING' && mode === 'staff' && canManage && <Button size="sm" variant="secondary" onClick={() => setCancelling(a)}>{t('projects.cancelApproval')}</Button>}
                </div>
              </div>
              {a.content && <p className="mt-1 whitespace-pre-wrap text-sm text-slate-700">{a.content}</p>}
              <div className="mt-1 text-xs text-slate-500">
                {t('projects.requestedBy')}: {a.requestedByName ?? '—'} · {formatDateTime(a.requestedAt)}
                {a.respondedAt && <> · {t('projects.respondedBy')}: {a.respondedByName ?? '—'} · {formatDateTime(a.respondedAt)}</>}
              </div>
              {a.responseNote && <div className="mt-1 rounded bg-slate-50 px-2 py-1 text-xs text-slate-700">{a.responseNote}</div>}
            </li>
          ))}
        </ul>
      )}
      <RequestDialog open={requesting} onClose={() => setRequesting(false)} projectId={projectId} tasks={tasks} invalidate={invalidate} />
      <RespondDialog approval={responding?.a ?? null} approve={responding?.approve ?? true} onClose={() => setResponding(null)} basePath={basePath} invalidate={invalidate} />
      <ConfirmDialog open={!!cancelling} onClose={() => setCancelling(null)} loading={cancel.isPending} onConfirm={() => cancelling && cancel.mutate(cancelling.id)} />
    </div>
  );
}
