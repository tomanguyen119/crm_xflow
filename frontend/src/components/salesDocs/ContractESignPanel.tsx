import { useEffect, useState } from 'react';
import { ExternalLink, PenLine, Plus, RefreshCw, Trash2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { P } from '@/lib/permissions';
import type { Contract, FileItem } from '@/types/models';
import type { ESignRequest, ESignSetup, ESignSigner } from '@/types/salesDocs';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { DocBadge } from './DocBadge';

const OPEN = ['SENT', 'PARTIALLY_SIGNED'];
const blankSigner = (role: 'CUSTOMER' | 'COMPANY'): ESignSigner => ({ fullName: '', email: '', phone: '', role });
const emailOk = (e: string) => /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(e.trim());

/** Signers are valid when every row is complete and both parties sign. */
export function signersValid(signers: ESignSigner[]): boolean {
  return signers.length > 0 && signers.length <= 10 && signers.every((s) => s.fullName.trim() && emailOk(s.email))
    && signers.some((s) => s.role === 'CUSTOMER') && signers.some((s) => s.role === 'COMPANY');
}

function SendDialog({ contract, open, onClose }: { contract: Contract; open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const files = usePaged<FileItem>('files', { entityType: 'CONTRACT', entityId: contract.id }, open);
  const pdfs = (files.data?.items ?? []).filter((f) => f.fileName.toLowerCase().endsWith('.pdf'));
  const [fileId, setFileId] = useState<number | null>(null);
  const [signers, setSigners] = useState<ESignSigner[]>([blankSigner('CUSTOMER'), blankSigner('COMPANY')]);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setFileId(null); setTouched(false);
    setSigners([{ ...blankSigner('CUSTOMER'), fullName: contract.signedByCustomer ?? '' }, blankSigner('COMPANY')]);
  }, [open, contract.signedByCustomer]);
  useEffect(() => { if (open && fileId === null && pdfs.length) setFileId(pdfs[0].id); }, [open, fileId, pdfs]);
  const m = useApiMutation({
    fn: () => api.post<ESignRequest>(`contracts/${contract.id}/esign`, { fileId, signers: signers.map((s) => ({ ...s, phone: s.phone?.trim() || null })) }),
    invalidate: [['contract-esign', contract.id], ['contracts', contract.id]], success: t('salesDocs.esign.sent'), onSuccess: onClose,
  });
  const set = (i: number, patch: Partial<ESignSigner>) => setSigners((xs) => xs.map((x, n) => (n === i ? { ...x, ...patch } : x)));
  const valid = !!fileId && signersValid(signers);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={t('salesDocs.esign.sendTitle')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button icon={<PenLine className="h-4 w-4" />} loading={m.isPending} onClick={() => { setTouched(true); if (valid) m.mutate(); }}>{t('salesDocs.esign.send')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('salesDocs.esign.document')} required hint={t('salesDocs.esign.documentHint')} error={touched && !fileId ? t('validation.required') : undefined}>
          <Select value={fileId ?? ''} onChange={(e) => setFileId(e.target.value ? Number(e.target.value) : null)}>
            <option value="">{pdfs.length ? '—' : t('salesDocs.esign.noPdf')}</option>
            {pdfs.map((f) => <option key={f.id} value={f.id}>{f.fileName}{f.versionNo && f.versionNo > 1 ? ` (v${f.versionNo})` : ''}</option>)}
          </Select>
        </Field>
        <div>
          <div className="mb-1 flex items-center justify-between text-sm font-medium text-slate-700">
            {t('salesDocs.esign.signers')}
            <span className="flex gap-1">
              <Button size="sm" variant="ghost" icon={<Plus className="h-4 w-4" />} disabled={signers.length >= 10} onClick={() => setSigners((xs) => [...xs, blankSigner('CUSTOMER')])}>{t('salesDocs.esign.addSigner')}</Button>
            </span>
          </div>
          <div className="space-y-2">
            {signers.map((s, i) => (
              <div key={i} className="grid grid-cols-1 gap-2 sm:grid-cols-[1fr_1fr_8rem_8rem_auto]">
                <Input aria-label={t('salesDocs.esign.fullName')} placeholder={t('salesDocs.esign.fullName')} value={s.fullName} maxLength={200} invalid={touched && !s.fullName.trim()} onChange={(e) => set(i, { fullName: e.target.value })} />
                <Input aria-label={t('common.email')} placeholder={t('common.email')} type="email" value={s.email} maxLength={256} invalid={touched && !emailOk(s.email)} onChange={(e) => set(i, { email: e.target.value })} />
                <Input aria-label={t('common.phone')} placeholder={t('common.phone')} value={s.phone ?? ''} maxLength={30} onChange={(e) => set(i, { phone: e.target.value })} />
                <Select aria-label={t('salesDocs.esign.role')} value={s.role} onChange={(e) => set(i, { role: e.target.value })}>
                  <option value="CUSTOMER">{t('salesDocs.esign.roleCustomer')}</option><option value="COMPANY">{t('salesDocs.esign.roleCompany')}</option>
                </Select>
                <Button size="sm" variant="ghost" aria-label={t('common.delete')} icon={<Trash2 className="h-4 w-4" />} disabled={signers.length <= 1} onClick={() => setSigners((xs) => xs.filter((_, n) => n !== i))} />
              </div>
            ))}
          </div>
          {touched && !signersValid(signers) && <p className="mt-1 text-xs text-red-600">{t('salesDocs.esign.signersError')}</p>}
        </div>
      </div>
    </Modal>
  );
}

/** Contract e-signature through the configured eContract provider; without one it only explains what must be configured. */
export function ContractESignPanel({ contract }: { contract: Contract }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const setup = useApiQuery<ESignSetup>(['esign-setup'], 'contracts/esign/status');
  const list = useApiQuery<ESignRequest[]>(['contract-esign', contract.id], `contracts/${contract.id}/esign`);
  const [open, setOpen] = useState(false);
  const refresh = useApiMutation({
    fn: (id: number) => api.post<ESignRequest>(`contracts/${contract.id}/esign/${id}/refresh`),
    invalidate: [['contract-esign', contract.id], ['contracts', contract.id]], success: t('salesDocs.esign.refreshed'),
  });
  const rows = Array.isArray(list.data) ? list.data : [];
  const configured = !!setup.data?.configured;
  const hasOpen = rows.some((r) => OPEN.includes(r.status));
  const canSend = configured && can(P.ContractsSign) && contract.status === 'PENDING_SIGNATURE' && !hasOpen;
  return (
    <div className="space-y-4">
      {setup.data && !configured && (
        <div role="alert" data-testid="esign-not-configured" className="rounded-lg border border-amber-300 bg-amber-50 p-4 text-sm text-amber-900">
          <p className="font-semibold">{t('salesDocs.esign.notConfigured')}</p>
          <p className="mt-1">{t('salesDocs.esign.notConfiguredHint')}</p>
          <ul className="mt-2 list-disc pl-5">{setup.data.requiredSettings.map((s) => <li key={s}>{s}</li>)}</ul>
        </div>
      )}
      {setup.data && configured && !setup.data.callbackConfigured && <p className="text-sm text-amber-700">{t('salesDocs.esign.callbackMissing')}</p>}
      <Card title={t('salesDocs.esign.title')} bodyClassName="p-0"
        actions={canSend && <Button size="sm" icon={<PenLine className="h-4 w-4" />} onClick={() => setOpen(true)}>{t('salesDocs.esign.send')}</Button>}>
        <DataTable<ESignRequest> rows={rows} loading={list.isLoading} error={list.error}
          empty={<div className="py-6 text-center text-sm text-slate-500">{t('salesDocs.esign.empty')}</div>}
          columns={[
            { key: 'requestedAt', header: t('salesDocs.esign.requestedAt'), render: (r) => <div>{formatDateTime(r.requestedAt)}<div className="text-xs text-slate-500">{r.requestedByName}</div></div> },
            { key: 'fileName', header: t('salesDocs.esign.document'), render: (r) => <div>{r.fileName}<div className="font-mono text-xs text-slate-500">{r.provider} · {r.documentId}</div></div> },
            { key: 'signers', header: t('salesDocs.esign.signers'), render: (r) => <ul className="text-xs">{r.signers.map((s) => <li key={s.email}>{s.fullName} · {s.role === 'COMPANY' ? t('salesDocs.esign.roleCompany') : t('salesDocs.esign.roleCustomer')}</li>)}</ul> },
            { key: 'status', header: t('common.status'), render: (r) => <div><DocBadge kind="esign" code={r.status} />{r.lastError && <div className="text-xs text-red-600">{r.lastError}</div>}{r.signedAt && <div className="text-xs text-slate-500">{formatDateTime(r.signedAt)}</div>}</div> },
            { key: 'actions', header: '', render: (r) => (
              <span className="flex justify-end gap-1">
                {r.signingUrl && OPEN.includes(r.status) && <a className="inline-flex items-center gap-1 text-xs text-brand-700 hover:underline" href={r.signingUrl} target="_blank" rel="noreferrer"><ExternalLink className="h-3.5 w-3.5" />{t('salesDocs.esign.signingLink')}</a>}
                {configured && can(P.ContractsSign) && (OPEN.includes(r.status) || (r.status === 'SIGNED' && contract.status === 'PENDING_SIGNATURE')) && (
                  <Button size="sm" variant="ghost" icon={<RefreshCw className="h-4 w-4" />} loading={refresh.isPending && refresh.variables === r.id} onClick={() => refresh.mutate(r.id)}>{t('salesDocs.esign.refresh')}</Button>
                )}
              </span>
            ) },
          ]} />
      </Card>
      <SendDialog contract={contract} open={open} onClose={() => setOpen(false)} />
    </div>
  );
}
