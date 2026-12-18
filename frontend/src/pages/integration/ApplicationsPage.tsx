import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { formatDateTime } from '@/lib/format';
import { usePaged } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { Card, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { BoolBadge } from '@/components/ui/Badge';

export interface IntegrationApp {
  id: number; code: string; name: string; website?: string | null; productLine?: string | null; apiKeyPrefix?: string | null; requireSignature: boolean;
  ipAllowlist?: string | null; rateLimitPerMinute: number; callbackUrl?: string | null; syncEnabled: boolean; syncEventsCsv?: string | null;
  defaultOwnerUserId?: number | null; isActive: boolean; keyRotatedAt?: string | null; lastRequestAt?: string | null; rowVersion?: string; hasCallbackSecret?: boolean;
}

export default function ApplicationsPage() {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const nav = useNavigate();
  const list = usePaged<IntegrationApp>('integration/applications', {});
  return (
    <div>
      <PageHeader title={t('integration.applications')} />
      <Card bodyClassName="p-0">
        <DataTable<IntegrationApp> rows={list.data?.items} loading={list.isLoading} error={list.error} onRetry={() => void list.refetch()} onRowClick={(a) => nav(`/integration/applications/${a.id}`)}
          columns={[
            { key: 'code', header: t('common.code'), render: (a) => <span className="font-mono text-xs">{a.code}</span> },
            { key: 'name', header: t('common.name'), render: (a) => <span className="font-medium">{a.name}</span> },
            { key: 'website', header: t('integration.website') },
            { key: 'productLine', header: t('integration.productLine'), render: (a) => label('productLine', a.productLine) },
            { key: 'apiKeyPrefix', header: t('integration.keyPrefix'), render: (a) => (a.apiKeyPrefix ? <code className="text-xs">{a.apiKeyPrefix}…</code> : <span className="text-amber-700">{t('common.notConfigured')}</span>) },
            { key: 'syncEnabled', header: t('integration.syncEnabled'), render: (a) => <BoolBadge value={a.syncEnabled} yes={t('common.enabled')} no={t('common.disabled')} /> },
            { key: 'lastRequestAt', header: t('integration.lastRequestAt'), render: (a) => formatDateTime(a.lastRequestAt) },
            { key: 'isActive', header: t('common.status'), render: (a) => <BoolBadge value={a.isActive} yes={t('common.active')} no={t('common.inactive')} /> },
          ]} />
      </Card>
    </div>
  );
}
