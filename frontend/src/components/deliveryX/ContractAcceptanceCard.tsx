import { useState } from 'react';
import { Link } from 'react-router-dom';
import { BadgeCheck, ClipboardCheck } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { errorMessage } from '@/lib/errors';
import { formatDate, formatDateTime, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid } from '@/components/ui/Card';
import { Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { ContactSelect } from '@/components/shared/pickers';

/** GET /contracts/{id}/acceptance. */
export interface ContractAcceptance {
  contractId: number; contractCode: string; contractStatus: string; accepted: boolean; acceptedAt?: string | null; acceptedDate?: string | null;
  source?: 'PORTAL' | 'MANUAL' | null; acceptedByName?: string | null; acceptedByUserId?: number | null; acceptedByContactId?: number | null;
  acceptedByContactName?: string | null; approvalId?: number | null; approvalTitle?: string | null; projectId?: number | null; projectCode?: string | null;
  fileId?: number | null; fileName?: string | null; fileVersionNo?: number | null; note?: string | null; recordedByName?: string | null;
  canRecord: boolean; deploymentProjectId?: number | null;
}

/** Contract statuses in which an acceptance can be recorded (ContractAcceptanceService.AcceptableStatuses). */
export const AcceptableContractStatuses = ['SIGNED', 'IN_PROGRESS', 'COMPLETED'];

async function uploadAcceptanceFile(entityType: 'CONTRACT' | 'PROJECT', entityId: number, file: File): Promise<number> {
  const fd = new FormData();
  fd.append('file', file);
  fd.append('entityType', entityType);
  fd.append('entityId', String(entityId));
  fd.append('category', 'ACCEPTANCE');
  const res = await api.post<{ id: number }>('files', fd);
  return res.id;
}

function ManualAcceptanceDialog({ contractId, customerId, acceptance, onClose }: { contractId: number; customerId: number; acceptance: ContractAcceptance; onClose: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [date, setDate] = useState(todayInput());
  const [signer, setSigner] = useState('');
  const [contactId, setContactId] = useState<number | null>(null);
  const [note, setNote] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [touched, setTouched] = useState(false);
  // the signed minutes are filed on the contract (contracts.update) or else on its deployment project
  const target: { type: 'CONTRACT' | 'PROJECT'; id: number } | null = can(P.ContractsUpdate) ? { type: 'CONTRACT', id: contractId }
    : acceptance.deploymentProjectId ? { type: 'PROJECT', id: acceptance.deploymentProjectId } : null;
  const save = useApiMutation({
    fn: async () => {
      const fileId = await uploadAcceptanceFile(target!.type, target!.id, file!);
      return api.post(`contracts/${contractId}/acceptance`, { acceptedDate: date, acceptedByName: signer.trim() || null, contactId, fileId, note: note.trim() || null });
    },
    invalidate: [['contracts', contractId, 'acceptance'], ['contracts', contractId]],
    success: t('deliveryX.acceptance.recorded'),
    onSuccess: onClose,
  });
  const errors = {
    date: !date ? t('validation.required') : date > todayInput() ? t('deliveryX.acceptance.futureDate') : undefined,
    signer: !signer.trim() && !contactId ? t('deliveryX.acceptance.signerRequired') : undefined,
    file: !file ? t('validation.required') : undefined,
  };
  const valid = !errors.date && !errors.signer && !errors.file && !!target;
  return (
    <Modal open onClose={onClose} title={t('deliveryX.acceptance.record')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (valid) save.mutate(); }}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('deliveryX.acceptance.acceptedDate')} required htmlFor="acc-date" error={touched ? errors.date : undefined}>
          <Input id="acc-date" type="date" max={todayInput()} value={date} onChange={(e) => setDate(e.target.value)} />
        </Field>
        <Field label={t('deliveryX.acceptance.contact')} htmlFor="acc-contact"><ContactSelect id="acc-contact" customerId={customerId} value={contactId} onChange={setContactId} /></Field>
        <Field label={t('deliveryX.acceptance.signer')} className="sm:col-span-2" htmlFor="acc-signer" error={touched ? errors.signer : undefined} hint={t('deliveryX.acceptance.signerHint')}>
          <Input id="acc-signer" maxLength={200} value={signer} onChange={(e) => setSigner(e.target.value)} />
        </Field>
        <Field label={t('deliveryX.acceptance.minutesFile')} required className="sm:col-span-2" htmlFor="acc-file" error={touched ? errors.file : undefined}
          hint={target ? undefined : t('deliveryX.acceptance.noFileTarget')}>
          <input id="acc-file" type="file" className="block w-full text-sm" disabled={!target} onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </Field>
        <Field label={t('deliveryX.acceptance.note')} className="sm:col-span-2" htmlFor="acc-note"><Textarea id="acc-note" rows={3} maxLength={2000} value={note} onChange={(e) => setNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

/**
 * Acceptance (nghiệm thu) of a contract: recorded automatically when the customer approves the project's ACCEPTANCE request on the portal,
 * or manually by staff with contracts.acceptance from the signed minutes (date + scanned file required).
 */
export function ContractAcceptanceCard({ contractId, customerId }: { contractId: number; customerId: number }) {
  const { t } = useTranslation();
  const toast = useToast();
  const [recording, setRecording] = useState(false);
  const q = useApiQuery<ContractAcceptance>(['contracts', contractId, 'acceptance'], `contracts/${contractId}/acceptance`);
  const a = q.data;
  if (!a || (!a.accepted && !AcceptableContractStatuses.includes(a.contractStatus))) return null;
  const download = () => void api.download(`files/${a.fileId}/download`, a.fileName ?? 'acceptance').catch((e) => toast.error(errorMessage(e)));
  return (
    <Card className="mb-4" title={<span className="flex items-center gap-2"><ClipboardCheck className="h-4 w-4 text-brand-600" />{t('deliveryX.acceptance.title')}</span>}
      actions={a.canRecord && <Button size="sm" icon={<BadgeCheck className="h-4 w-4" />} onClick={() => setRecording(true)}>{t('deliveryX.acceptance.record')}</Button>}>
      {a.accepted ? (
        <div data-testid="contract-accepted">
          <div className="mb-2 flex flex-wrap items-center gap-2">
            <Badge tone="success">{t('deliveryX.acceptance.accepted')}</Badge>
            <Badge tone={a.source === 'PORTAL' ? 'info' : 'neutral'}>{t(`deliveryX.acceptance.source.${a.source ?? 'MANUAL'}`)}</Badge>
          </div>
          <InfoGrid cols={3} items={[
            { label: t('deliveryX.acceptance.acceptedDate'), value: formatDate(a.acceptedDate ?? a.acceptedAt) },
            { label: t('deliveryX.acceptance.signer'), value: [a.acceptedByContactName, a.acceptedByName].filter(Boolean).filter((v, i, arr) => arr.indexOf(v) === i).join(' · ') || '—' },
            { label: t('deliveryX.acceptance.recordedAt'), value: `${formatDateTime(a.acceptedAt)}${a.recordedByName ? ` · ${a.recordedByName}` : ''}` },
            {
              label: t('deliveryX.acceptance.minutesFile'), value: a.fileId
                ? <button type="button" className="text-brand-700 hover:underline" onClick={download}>{a.fileName ?? `#${a.fileId}`}{a.fileVersionNo ? ` · v${a.fileVersionNo}` : ''}</button> : '—',
            },
            {
              label: t('deliveryX.acceptance.approval'), value: a.approvalId && a.projectId
                ? <Link className="text-brand-700 hover:underline" to={`/projects/${a.projectId}?tab=approvals`}>{a.projectCode ? `${a.projectCode} · ` : ''}{a.approvalTitle ?? `#${a.approvalId}`}</Link> : '—',
            },
            ...(a.note ? [{ label: t('deliveryX.acceptance.note'), value: <span className="whitespace-pre-wrap">{a.note}</span>, full: true }] : []),
          ]} />
        </div>
      ) : (
        <p className="text-sm text-slate-600" data-testid="contract-not-accepted">
          {t('deliveryX.acceptance.notAccepted')}{' '}
          {a.deploymentProjectId
            ? <Link className="text-brand-700 hover:underline" to={`/projects/${a.deploymentProjectId}?tab=approvals`}>{t('deliveryX.acceptance.sendFromProject')}</Link>
            : t('deliveryX.acceptance.noProject')}
        </p>
      )}
      {recording && <ManualAcceptanceDialog contractId={contractId} customerId={customerId} acceptance={a} onClose={() => setRecording(false)} />}
    </Card>
  );
}
