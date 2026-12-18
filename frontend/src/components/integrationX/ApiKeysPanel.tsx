import { useState } from 'react';
import { Ban, KeyRound, ShieldAlert } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { MAX_OVERLAP_HOURS, keyTone, overlapValid, type ApiKey, type Credentials } from '@/lib/integrationX';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { Field, Input } from '@/components/ui/form';
import { Modal, PromptDialog } from '@/components/ui/Modal';
import { SecretRevealDialog } from '@/components/shared/SecretReveal';

/** API keys of an application: rotation with an overlap window, revoke, last used. */
export function ApiKeysPanel({ applicationId }: { applicationId: number }) {
  const { t } = useTranslation();
  const keysKey = ['integration/applications', applicationId, 'keys'];
  const q = useApiQuery<ApiKey[]>(keysKey, `integration/applications/${applicationId}/keys`);
  const [rotateOpen, setRotateOpen] = useState(false);
  const [overlap, setOverlap] = useState('24');
  const [touched, setTouched] = useState(false);
  const [creds, setCreds] = useState<Credentials | null>(null);
  const [revoke, setRevoke] = useState<ApiKey | null>(null);
  const rotate = useApiMutation({
    fn: () => api.post<Credentials>(`integration/applications/${applicationId}/rotate-key?overlapHours=${Number(overlap)}`),
    invalidate: [['integration/applications']], success: false,
    onSuccess: (r) => { setRotateOpen(false); setCreds(r); },
  });
  const revokeM = useApiMutation({
    fn: (reason: string) => api.post(`integration/applications/${applicationId}/keys/${revoke!.id}/revoke`, { reason: reason || null }),
    invalidate: [['integration/applications']], success: t('integrationX.keys.revoked'), onSuccess: () => setRevoke(null),
  });
  const overlapOk = overlapValid(overlap);
  return (
    <Card title={t('integrationX.keys.title')} bodyClassName="p-0"
      actions={<Button size="sm" variant="danger" icon={<KeyRound className="h-4 w-4" />} onClick={() => { setOverlap('24'); setTouched(false); setRotateOpen(true); }}>{t('integration.rotateKey')}</Button>}>
      <DataTable<ApiKey> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} empty={t('integrationX.keys.empty')}
        rowClassName={(r) => (r.status === 'REVOKED' || r.status === 'EXPIRED' ? 'opacity-60' : undefined)}
        columns={[
          { key: 'keyPrefix', header: t('integration.keyPrefix'), render: (r) => <code className="text-xs">{r.keyPrefix}…</code> },
          { key: 'status', header: t('common.status'), render: (r) => <Badge tone={keyTone[r.status] ?? 'neutral'}>{tx(`integrationX.keyStatus.${r.status}`)}</Badge> },
          { key: 'createdAt', header: t('common.createdAt'), render: (r) => formatDateTime(r.createdAt) },
          { key: 'expiresAt', header: t('integrationX.keys.expiresAt'), render: (r) => formatDateTime(r.expiresAt) },
          { key: 'lastUsedAt', header: t('integrationX.lastUsed'), render: (r) => (r.lastUsedAt ? <span>{formatDateTime(r.lastUsedAt)}<span className="block text-xs text-slate-500">{r.lastUsedIp}</span></span> : t('integrationX.never')) },
          { key: 'revokedAt', header: t('integrationX.keys.revokedAt'), render: (r) => (r.revokedAt ? <span title={r.revokeReason ?? undefined}>{formatDateTime(r.revokedAt)}</span> : '—') },
          { key: 'actions', header: '', align: 'right', render: (r) => (r.status === 'ACTIVE' || r.status === 'EXPIRING') && (
            <Button size="sm" variant="ghost" icon={<Ban className="h-4 w-4 text-red-600" />} onClick={() => setRevoke(r)}>{t('integrationX.keys.revoke')}</Button>
          ) },
        ]} />
      <Modal open={rotateOpen} onClose={() => setRotateOpen(false)} title={t('integration.rotateKey')}
        footer={<><Button variant="secondary" onClick={() => setRotateOpen(false)}>{t('common.cancel')}</Button>
          <Button variant="danger" loading={rotate.isPending} onClick={() => { setTouched(true); if (overlapOk) rotate.mutate(); }}>{t('integration.confirmRotate')}</Button></>}>
        <div className="space-y-3">
          <Field label={t('integrationX.keys.overlapHours')} hint={t('integrationX.keys.overlapHint', { max: MAX_OVERLAP_HOURS })}
            error={touched && !overlapOk ? t('validation.range', { min: 0, max: MAX_OVERLAP_HOURS }) : undefined}>
            <Input aria-label={t('integrationX.keys.overlapHours')} type="number" min={0} max={MAX_OVERLAP_HOURS} value={overlap} onChange={(e) => setOverlap(e.target.value)} />
          </Field>
          <div className="flex gap-2 text-sm text-slate-700"><ShieldAlert className="h-5 w-5 shrink-0 text-red-600" />
            {Number(overlap) > 0 ? t('integrationX.keys.overlapWarning', { hours: Number(overlap) }) : t('integration.rotateWarning')}
          </div>
        </div>
      </Modal>
      <SecretRevealDialog open={!!creds} onClose={() => setCreds(null)} title={t('integration.rotateKey')} secrets={creds ? [
        { label: t('integration.apiKey'), value: creds.apiKey }, { label: t('integration.hmacSecret'), value: creds.hmacSecret },
      ] : []} />
      <PromptDialog open={!!revoke} onClose={() => setRevoke(null)} title={t('integrationX.keys.revoke')} label={t('integrationX.reason')} danger
        loading={revokeM.isPending} onSubmit={(reason) => revokeM.mutate(reason)}>
        <p className="mb-3 text-sm text-slate-600">{t('integrationX.keys.revokeHint', { prefix: revoke?.keyPrefix ?? '' })}</p>
      </PromptDialog>
    </Card>
  );
}
