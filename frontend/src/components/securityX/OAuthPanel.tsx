import { useState } from 'react';
import { Ban } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { keyTone } from '@/lib/integrationX';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { PromptDialog } from '@/components/ui/Modal';
import { QueryView } from '@/components/ui/states';

export interface OAuthClient { keyId: number; clientId: string; status: string; expiresAt?: string | null }
export interface OAuthToken {
  tokenId: string; keyPrefix: string; scopesCsv: string; issuedAt: string; expiresAt: string; clientIp?: string | null;
  lastUsedAt?: string | null; revokedAt?: string | null; revokedReason?: string | null;
}
export interface OAuthInfo {
  tokenPath: string; grantType: string; tokenMinutes: number; signatureRequired: boolean; scopes: string[];
  clients: OAuthClient[]; activeTokens: number; recentTokens: OAuthToken[];
}

/** ACTIVE / EXPIRED / REVOKED of an issued token at `now`. */
export function tokenStatus(tk: OAuthToken, now: number = Date.now()): 'ACTIVE' | 'EXPIRED' | 'REVOKED' {
  if (tk.revokedAt) return 'REVOKED';
  return new Date(tk.expiresAt).getTime() > now ? 'ACTIVE' : 'EXPIRED';
}
const tokenTone: Record<string, Tone> = { ACTIVE: 'success', EXPIRED: 'neutral', REVOKED: 'danger' };

/** OAuth2 client-credentials details of an integration application: how to get a token, clients, issued tokens and revoke-all. */
export function OAuthPanel({ applicationId }: { applicationId: number }) {
  const { t } = useTranslation();
  const key = ['integration/applications', applicationId, 'oauth'];
  const q = useApiQuery<OAuthInfo>(key, `integration/applications/${applicationId}/oauth`);
  const [confirm, setConfirm] = useState(false);
  const revoke = useApiMutation({
    fn: (reason: string) => api.post<{ revoked: number }>(`integration/applications/${applicationId}/oauth/revoke-tokens`, { reason: reason.trim() || null }),
    invalidate: [key], success: (r) => t('securityX.oauth.revoked', { count: r?.revoked ?? 0 }), onSuccess: () => setConfirm(false),
  });
  return (
    <QueryView query={q}>
      {(info) => (
        <div className="space-y-4">
          <Card title={t('securityX.oauth.title')}
            actions={<Button size="sm" variant="danger" icon={<Ban className="h-4 w-4" />} disabled={info.activeTokens === 0} onClick={() => setConfirm(true)}>{t('securityX.oauth.revoke')}</Button>}>
            <p className="mb-3 text-sm text-slate-600">{t('securityX.oauth.intro')}</p>
            <InfoGrid items={[
              { label: t('securityX.oauth.tokenEndpoint'), value: <code className="text-xs">POST {info.tokenPath}</code> },
              { label: t('securityX.oauth.grantType'), value: <code className="text-xs">{info.grantType}</code> },
              { label: t('securityX.oauth.tokenLifetime'), value: t('securityX.oauth.minutes', { count: info.tokenMinutes }) },
              { label: t('securityX.oauth.activeTokens'), value: info.activeTokens },
              { label: t('securityX.oauth.clientSecret'), value: <span className="text-xs text-slate-600">{t('securityX.oauth.clientSecretHint')}</span> },
              { label: t('securityX.oauth.signature'), value: info.signatureRequired ? t('securityX.oauth.signatureRequired') : t('securityX.oauth.signatureOptional') },
              { label: t('securityX.oauth.scopes'), value: <span className="flex flex-wrap gap-1">{info.scopes.map((s) => <Badge key={s} tone="info">{s}</Badge>)}</span> },
              { label: t('securityX.oauth.clients'), value: (
                <span className="flex flex-wrap gap-1">
                  {info.clients.map((c) => <Badge key={c.keyId} tone={keyTone[c.status] ?? 'neutral'}><code>{c.clientId}</code> · {tx(`integrationX.keyStatus.${c.status}`)}</Badge>)}
                </span>
              ) },
            ]} />
          </Card>
          <Card title={t('securityX.oauth.recent')} bodyClassName="p-0">
            <DataTable<OAuthToken> rows={info.recentTokens} empty={t('securityX.oauth.empty')} rowKey={(r) => r.tokenId}
              columns={[
                { key: 'keyPrefix', header: t('securityX.oauth.clientId'), render: (r) => <code className="text-xs">{r.keyPrefix}</code> },
                { key: 'status', header: t('common.status'), render: (r) => { const s = tokenStatus(r); return <Badge tone={tokenTone[s]}>{tx(`securityX.oauth.status.${s}`)}</Badge>; } },
                { key: 'scopesCsv', header: t('securityX.oauth.scopes'), render: (r) => <span className="text-xs">{r.scopesCsv.split(',').join(', ')}</span> },
                { key: 'issuedAt', header: t('securityX.oauth.issuedAt'), render: (r) => formatDateTime(r.issuedAt) },
                { key: 'expiresAt', header: t('securityX.oauth.expiresAt'), render: (r) => formatDateTime(r.expiresAt) },
                { key: 'lastUsedAt', header: t('securityX.oauth.lastUsed'), render: (r) => (r.lastUsedAt ? formatDateTime(r.lastUsedAt) : t('integrationX.never')) },
                { key: 'clientIp', header: t('securityX.oauth.clientIp'), render: (r) => r.clientIp ?? '—' },
                { key: 'revokedAt', header: t('integrationX.keys.revokedAt'), render: (r) => (r.revokedAt ? <span title={r.revokedReason ?? undefined}>{formatDateTime(r.revokedAt)}</span> : '—') },
              ]} />
          </Card>
          <PromptDialog open={confirm} onClose={() => setConfirm(false)} title={t('securityX.oauth.revoke')} label={t('integrationX.reason')} danger
            loading={revoke.isPending} onSubmit={(reason) => revoke.mutate(reason)}>
            <p className="mb-3 text-sm text-slate-600">{t('securityX.oauth.revokeHint')}</p>
          </PromptDialog>
        </div>
      )}
    </QueryView>
  );
}
