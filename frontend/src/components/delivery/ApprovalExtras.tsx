import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { BellRing, History, RotateCcw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import type { ProjectApproval } from '@/types/delivery';
import type { ProjectDocument } from '@/types/projectDocuments';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';

/** One step of a customer approval request (GET …/approvals/{id}/history). */
export interface ApprovalHistoryEntry {
  id: number; approvalId: number; approvalTitle: string; eventType: string; createdAt: string; actorName?: string | null; actorIsCustomer: boolean;
  note?: string | null; fileId?: number | null; fileVersionNo?: number | null; fileName?: string | null; relatedApprovalId?: number | null;
}

/** File of an approval request as shown to staff and customers: name and the exact version sent for approval. */
export function approvalFileLabel(a: Pick<ProjectApproval, 'fileName' | 'fileVersionNo'>): string | null {
  if (!a.fileName && a.fileVersionNo == null) return null;
  return [a.fileName, a.fileVersionNo != null ? `v${a.fileVersionNo}` : null].filter(Boolean).join(' · ');
}

/** Uploads a new file for an approval request; it is shared with the customer straight away (the customer has to open it). */
export async function uploadApprovalFile(projectId: number, file: File): Promise<number> {
  const fd = new FormData();
  fd.append('file', file);
  fd.append('entityType', 'PROJECT');
  fd.append('entityId', String(projectId));
  fd.append('category', 'APPROVAL');
  fd.append('isCustomerVisible', 'true');
  const res = await api.post<{ id: number }>('files', fd);
  return res.id;
}

/**
 * Picks an existing project document and one of its versions for an approval request. Only versions shared with the customer can be
 * chosen (the customer must be able to open the file); `onChange` receives the file id of the chosen version or null.
 */
export function ApprovalDocumentPicker({ projectId, value, onChange }: { projectId: number; value: number | null; onChange: (fileId: number | null) => void }) {
  const { t } = useTranslation();
  const docs = useQuery({ queryKey: ['projects', projectId, 'documents'], queryFn: () => api.get<ProjectDocument[]>(`projects/${projectId}/documents`) });
  const [rootId, setRootId] = useState<number | null>(null);
  const classified = useMemo(() => (docs.data ?? []).filter((d) => d.docType), [docs.data]);
  const current = classified.find((d) => d.rootFileId === rootId) ?? null;
  const versions = useQuery({
    queryKey: ['projects', projectId, 'documents', current?.fileId, 'versions'],
    queryFn: () => api.get<ProjectDocument[]>(`projects/${projectId}/documents/${current!.fileId}/versions`),
    enabled: !!current,
  });
  const pickDoc = (v: string) => {
    const id = v ? Number(v) : null;
    setRootId(id);
    const doc = classified.find((d) => d.rootFileId === id);
    onChange(doc && doc.visibility === 'CUSTOMER' ? doc.fileId : null);
  };
  return (
    <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
      <Field label={t('deliveryX.approval.document')} required htmlFor="approval-doc" hint={t('deliveryX.approval.documentHint')}>
        <Select id="approval-doc" value={rootId ?? ''} disabled={docs.isLoading} onChange={(e) => pickDoc(e.target.value)}>
          <option value="">{docs.isLoading ? t('common.loading') : t('common.select')}</option>
          {classified.map((d) => <option key={d.rootFileId} value={d.rootFileId}>{d.title || d.fileName} (v{d.versionNo})</option>)}
        </Select>
      </Field>
      <Field label={t('deliveryX.approval.version')} required htmlFor="approval-version">
        <Select id="approval-version" value={value ?? ''} disabled={!current || versions.isLoading} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
          <option value="">{t('common.select')}</option>
          {(versions.data ?? []).map((v) => (
            <option key={v.fileId} value={v.fileId} disabled={v.visibility !== 'CUSTOMER'}>
              v{v.versionNo} · {v.fileName}{v.visibility !== 'CUSTOMER' ? ` — ${t('deliveryX.approval.notShared')}` : ''}
            </option>
          ))}
        </Select>
      </Field>
    </div>
  );
}

const eventTone: Record<string, Tone> = { REQUESTED: 'info', REMINDED: 'warning', APPROVED: 'success', REJECTED: 'danger', CANCELLED: 'neutral', RE_REQUESTED: 'brand' };

/** History of an approval request and the requests it was re-sent from / as (request, reminders, response, cancellation, re-request). */
export function ApprovalHistoryDialog({ basePath, approval, onClose }: { basePath: string; approval: ProjectApproval; onClose: () => void }) {
  const { t } = useTranslation();
  const q = useQuery({
    queryKey: [basePath, 'approvals', approval.id, 'history'],
    queryFn: () => api.get<ApprovalHistoryEntry[]>(`${basePath}/approvals/${approval.id}/history`),
  });
  return (
    <Modal open onClose={onClose} size="lg" title={`${t('deliveryX.approval.history')} — ${approval.title}`}>
      {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} />
        : !q.data?.length ? <EmptyState /> : (
          <ol className="space-y-3 border-l border-slate-200 pl-4" data-testid="approval-history">
            {q.data.map((e) => (
              <li key={e.id} className="relative">
                <span className="absolute -left-[21px] top-1.5 h-2.5 w-2.5 rounded-full bg-slate-300" />
                <div className="flex flex-wrap items-center gap-2 text-sm">
                  <Badge tone={eventTone[e.eventType] ?? 'neutral'}>{t(`deliveryX.approval.events.${e.eventType}` as never, { defaultValue: e.eventType })}</Badge>
                  <span className="text-slate-700">{e.approvalTitle}</span>
                  <span className="text-xs text-slate-500">{formatDateTime(e.createdAt)}{e.actorName ? ` · ${e.actorName}` : ''}{e.actorIsCustomer ? ` (${t('deliveryX.approval.customer')})` : ''}</span>
                </div>
                {(e.fileName || e.fileVersionNo != null) && <div className="mt-0.5 text-xs text-slate-600">{t('deliveryX.approval.file')}: {approvalFileLabel(e)}</div>}
                {e.note && <div className="mt-1 whitespace-pre-wrap rounded bg-slate-50 px-2 py-1 text-xs text-slate-700">{e.note}</div>}
              </li>
            ))}
          </ol>
        )}
    </Modal>
  );
}

function ReRequestDialog({ projectId, approval, invalidate, onClose }: { projectId: number; approval: ProjectApproval; invalidate: unknown[][]; onClose: () => void }) {
  const { t } = useTranslation();
  const [title, setTitle] = useState(approval.title);
  const [content, setContent] = useState(approval.content ?? '');
  const [source, setSource] = useState<'same' | 'document' | 'upload'>('same');
  const [docFileId, setDocFileId] = useState<number | null>(null);
  const [file, setFile] = useState<File | null>(null);
  const save = useApiMutation({
    fn: async () => {
      const fileId = source === 'upload' ? await uploadApprovalFile(projectId, file!) : source === 'document' ? docFileId : null;
      return api.post(`projects/${projectId}/approvals/${approval.id}/re-request`, { title: title.trim() || null, content: content.trim() || null, fileId });
    },
    invalidate,
    success: t('deliveryX.approval.reRequested'),
    onSuccess: onClose,
  });
  const valid = !!title.trim() && (source === 'same' || (source === 'document' ? !!docFileId : !!file));
  return (
    <Modal open onClose={onClose} title={`${t('deliveryX.approval.reRequest')} — ${approval.title}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!valid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.submit')}</Button></>}>
      <div className="space-y-3">
        {approval.responseNote && <div className="rounded bg-red-50 px-3 py-2 text-sm text-red-800">{t('deliveryX.approval.customerFeedback')}: {approval.responseNote}</div>}
        <Field label={t('projects.approvalTitle')} required htmlFor="rr-title"><Input id="rr-title" value={title} maxLength={300} onChange={(e) => setTitle(e.target.value)} /></Field>
        <Field label={t('projects.content')} htmlFor="rr-content"><Textarea id="rr-content" rows={3} value={content} onChange={(e) => setContent(e.target.value)} /></Field>
        <Field label={t('deliveryX.approval.fileSource')} htmlFor="rr-source">
          <Select id="rr-source" value={source} onChange={(e) => setSource(e.target.value as typeof source)}>
            <option value="same">{approval.fileId ? t('deliveryX.approval.sameFile', { file: approvalFileLabel(approval) ?? '' }) : t('deliveryX.approval.noFile')}</option>
            <option value="document">{t('deliveryX.approval.fromDocuments')}</option>
            <option value="upload">{t('deliveryX.approval.uploadNew')}</option>
          </Select>
        </Field>
        {source === 'document' && <ApprovalDocumentPicker projectId={projectId} value={docFileId} onChange={setDocFileId} />}
        {source === 'upload' && <Field label={t('projects.file')} required htmlFor="rr-file"><input id="rr-file" type="file" className="block w-full text-sm" onChange={(e) => setFile(e.target.files?.[0] ?? null)} /></Field>}
      </div>
    </Modal>
  );
}

/**
 * Extra actions on one approval request: history (staff and portal), reminder to the customer for a pending request and re-sending a
 * rejected / cancelled one (staff with projects.manage).
 */
export function ApprovalExtraActions({ mode, projectId, approval, approvals, canManage, invalidate }: {
  mode: 'staff' | 'portal'; projectId: number; approval: ProjectApproval; approvals: ProjectApproval[]; canManage?: boolean; invalidate: unknown[][];
}) {
  const { t } = useTranslation();
  const [dialog, setDialog] = useState<'history' | 'reRequest' | null>(null);
  const basePath = mode === 'portal' ? `portal/projects/${projectId}` : `projects/${projectId}`;
  const remind = useApiMutation({ fn: () => api.post(`projects/${projectId}/approvals/${approval.id}/remind`, {}), invalidate, success: t('deliveryX.approval.reminded') });
  const staff = mode === 'staff' && canManage;
  const reRequested = approvals.some((x) => x.previousApprovalId === approval.id);
  return (
    <>
      <Button size="sm" variant="ghost" icon={<History className="h-4 w-4" />} onClick={() => setDialog('history')}>{t('deliveryX.approval.history')}</Button>
      {staff && approval.status === 'PENDING' && (
        <Button size="sm" variant="ghost" icon={<BellRing className="h-4 w-4" />} loading={remind.isPending} onClick={() => remind.mutate()}
          title={approval.lastRemindedAt ? t('deliveryX.approval.lastReminded', { at: formatDateTime(approval.lastRemindedAt), count: approval.reminderCount ?? 0 }) : undefined}>
          {t('deliveryX.approval.remind')}
        </Button>
      )}
      {staff && (approval.status === 'REJECTED' || approval.status === 'CANCELLED') && !reRequested && (
        <Button size="sm" variant="secondary" icon={<RotateCcw className="h-4 w-4" />} onClick={() => setDialog('reRequest')}>{t('deliveryX.approval.reRequest')}</Button>
      )}
      {dialog === 'history' && <ApprovalHistoryDialog basePath={basePath} approval={approval} onClose={() => setDialog(null)} />}
      {dialog === 'reRequest' && <ReRequestDialog projectId={projectId} approval={approval} invalidate={invalidate} onClose={() => setDialog(null)} />}
    </>
  );
}
