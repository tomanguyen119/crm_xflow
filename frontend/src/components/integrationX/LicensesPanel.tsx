import { useEffect, useState } from 'react';
import { Ban, Eye, KeyRound, PauseCircle, PlayCircle, Unlink } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, todayInput } from '@/lib/format';
import { useApiMutation, useApiQuery, usePaged } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { licenseActions, licenseTone, type License, type LicenseAction } from '@/lib/integrationX';
import { P } from '@/lib/permissions';
import type { QuotationItem } from '@/types/models';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input, Select, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal, PromptDialog } from '@/components/ui/Modal';
import { SecretRevealDialog } from '@/components/shared/SecretReveal';

const LICENSE_ITEM_TYPES = ['LICENSE', 'UPGRADE'];

function IssueLicenseModal({ open, onClose, contractId, lines, onIssued }: {
  open: boolean; onClose: () => void; contractId: number; lines: QuotationItem[]; onIssued: (key: string) => void;
}) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const apps = usePaged<{ id: number; name: string; isActive: boolean }>('integration/applications', {}, open && can(P.IntegrationManage));
  const [itemId, setItemId] = useState('');
  const [appId, setAppId] = useState('');
  const [expiresAt, setExpiresAt] = useState('');
  const [notes, setNotes] = useState('');
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setItemId(lines.length === 1 && lines[0].id ? String(lines[0].id) : ''); setAppId(''); setExpiresAt(''); setNotes(''); setTouched(false);
  }, [open, lines]);
  const expiresInvalid = !!expiresAt && expiresAt < todayInput();
  const invalid = !itemId || expiresInvalid;
  const issue = useApiMutation({
    fn: () => api.post<{ activationKey: string }>('licenses', {
      contractId, contractItemId: Number(itemId), applicationId: appId ? Number(appId) : null, expiresAt: expiresAt || null, notes: notes.trim() || null,
    }),
    invalidate: [['licenses']], success: t('integrationX.licenses.issued'),
    onSuccess: (r) => { onClose(); onIssued(r.activationKey); },
  });
  return (
    <Modal open={open} onClose={onClose} title={t('integrationX.licenses.issue')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button loading={issue.isPending} onClick={() => { setTouched(true); if (!invalid) issue.mutate(); }}>{t('integrationX.licenses.issue')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('integrationX.licenses.line')} required error={touched && !itemId ? t('validation.required') : undefined}>
          <Select aria-label={t('integrationX.licenses.line')} value={itemId} onChange={(e) => setItemId(e.target.value)}>
            <option value="">{t('common.select')}</option>
            {lines.map((l) => <option key={l.id} value={l.id}>{`#${l.lineNumber ?? ''} · ${l.description}`}</option>)}
          </Select>
        </Field>
        {can(P.IntegrationManage) && (
          <Field label={t('integrationX.licenses.application')} hint={t('integrationX.licenses.applicationHint')}>
            <Select aria-label={t('integrationX.licenses.application')} value={appId} onChange={(e) => setAppId(e.target.value)}>
              <option value="">{t('integrationX.licenses.anyApplication')}</option>
              {(apps.data?.items ?? []).filter((a) => a.isActive).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
            </Select>
          </Field>
        )}
        <Field label={t('integrationX.licenses.expiresAt')} hint={t('integrationX.licenses.expiresHint')} error={touched && expiresInvalid ? t('integrationX.licenses.expiresPast') : undefined}>
          <Input aria-label={t('integrationX.licenses.expiresAt')} type="date" min={todayInput()} value={expiresAt} onChange={(e) => setExpiresAt(e.target.value)} />
        </Field>
        <Field label={t('integrationX.notes')}><Textarea value={notes} maxLength={1000} onChange={(e) => setNotes(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

const icons: Record<LicenseAction, typeof Eye> = { reveal: Eye, suspend: PauseCircle, reinstate: PlayCircle, revoke: Ban, reset: Unlink };

/** Licence activation keys of a signed contract: issue, reveal (audited), suspend / reinstate / revoke, release the domain binding. */
export function LicensesPanel({ contractId, items, signed }: { contractId: number; items?: QuotationItem[]; signed: boolean }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<License[]>(['licenses', { contractId }], 'licenses', { contractId });
  const [issuing, setIssuing] = useState(false);
  const [key, setKey] = useState<{ code: string; value: string } | null>(null);
  const [act, setAct] = useState<{ lic: License; action: LicenseAction } | null>(null);
  const lines = (items ?? []).filter((i) => i.id && i.productId && LICENSE_ITEM_TYPES.includes(i.itemType));
  const manage = can(P.LicensesManage);
  const done = () => setAct(null);
  const change = useApiMutation({
    fn: ({ id, action, reason }: { id: number; action: Exclude<LicenseAction, 'reveal'>; reason?: string }) =>
      api.post<License>(`licenses/${id}/${action}`, action === 'reinstate' ? undefined : { reason: reason || null }),
    invalidate: [['licenses']], success: (r) => t('integrationX.licenses.changed', { code: r.code }), onSuccess: done,
  });
  const reveal = useApiMutation({
    fn: (l: License) => api.post<{ activationKey: string }>(`licenses/${l.id}/reveal`).then((r) => ({ code: l.code, value: r.activationKey })),
    success: false, onSuccess: (r) => { done(); setKey(r); },
  });
  const run = (lic: License, action: LicenseAction) => (action === 'reveal' ? reveal.mutate(lic) : setAct({ lic, action }));
  return (
    <Card title={t('integrationX.licenses.title')} bodyClassName="p-0"
      actions={manage && (
        <Button size="sm" icon={<KeyRound className="h-4 w-4" />} disabled={!signed || lines.length === 0}
          title={!signed ? t('integrationX.licenses.onlySigned') : lines.length === 0 ? t('integrationX.licenses.noLines') : undefined}
          onClick={() => setIssuing(true)}>{t('integrationX.licenses.issue')}</Button>
      )}>
      <DataTable<License> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} empty={t('integrationX.licenses.empty')}
        rowClassName={(r) => (r.status === 'REVOKED' ? 'opacity-60' : undefined)}
        columns={[
          { key: 'code', header: t('common.code'), render: (r) => <div><span className="font-mono text-xs">{r.code}</span><div className="font-mono text-xs text-slate-500">{r.maskedKey}</div></div> },
          { key: 'product', header: t('integrationX.trials.product'), render: (r) => <div><div>{r.productName}</div>{r.applicationCode && <div className="text-xs text-slate-500">{r.applicationCode}</div>}</div> },
          { key: 'binding', header: t('integrationX.licenses.binding'), render: (r) => (r.instanceId
            ? <div><div>{r.activatedDomain ?? r.instanceId}</div><div className="text-xs text-slate-500">{t('integrationX.licenses.activatedAt', { at: formatDateTime(r.activatedAt) })}</div></div>
            : <span className="text-slate-500">{t('integrationX.licenses.notActivated')}</span>) },
          { key: 'expiresAt', header: t('integrationX.licenses.expiresAt'), render: (r) => (r.expiresAt ? formatDate(r.expiresAt) : t('integrationX.licenses.perpetual')) },
          { key: 'lastVerifiedAt', header: t('integrationX.licenses.lastVerified'), render: (r) => formatDateTime(r.lastVerifiedAt) },
          { key: 'status', header: t('common.status'), render: (r) => <span title={r.statusReason ?? undefined}><Badge tone={licenseTone[r.status] ?? 'neutral'}>{tx(`integrationX.licenseStatus.${r.status}`)}</Badge></span> },
          { key: 'actions', header: '', align: 'right', render: (r) => manage && (
            <div className="flex justify-end gap-1">
              {licenseActions(r.status).map((a) => {
                const Icon = icons[a];
                return <Button key={a} size="sm" variant="ghost" aria-label={t(`integrationX.licenses.actions.${a}`)} title={t(`integrationX.licenses.actions.${a}`)}
                  loading={a === 'reveal' && reveal.isPending && reveal.variables?.id === r.id}
                  icon={<Icon className={a === 'revoke' ? 'h-4 w-4 text-red-600' : 'h-4 w-4'} />} onClick={() => run(r, a)} />;
              })}
            </div>
          ) },
        ]} />
      <IssueLicenseModal open={issuing} onClose={() => setIssuing(false)} contractId={contractId} lines={lines} onIssued={(value) => setKey({ code: '', value })} />
      <SecretRevealDialog open={!!key} onClose={() => setKey(null)} title={t('integrationX.licenses.keyTitle')}
        secrets={key ? [{ label: key.code ? `${t('integrationX.licenses.activationKey')} · ${key.code}` : t('integrationX.licenses.activationKey'), value: key.value }] : []} />
      <ConfirmDialog open={act?.action === 'reinstate'} onClose={done} loading={change.isPending} title={t('integrationX.licenses.actions.reinstate')}
        message={t('integrationX.licenses.reinstateConfirm', { code: act?.lic.code ?? '' })} onConfirm={() => act && change.mutate({ id: act.lic.id, action: 'reinstate' })} />
      <PromptDialog open={act?.action === 'suspend' || act?.action === 'revoke' || act?.action === 'reset'} onClose={done}
        title={act ? `${t(`integrationX.licenses.actions.${act.action}`)} · ${act.lic.code}` : ''} label={t('integrationX.reason')}
        required={act?.action !== 'reset'} danger={act?.action !== 'reset'} loading={change.isPending}
        onSubmit={(reason) => act && act.action !== 'reveal' && change.mutate({ id: act.lic.id, action: act.action, reason })}>
        {act && <p className="mb-3 text-sm text-slate-600">{t(`integrationX.licenses.hints.${act.action}`)}</p>}
      </PromptDialog>
    </Card>
  );
}
