import { useEffect, useState } from 'react';
import { Save } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { ExtendOnModes, paymentTone, type ExtendOn, type RenewalCase, type RenewalExtension } from '@/lib/renewals';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid } from '@/components/ui/Card';
import { QueryView } from '@/components/ui/states';

/**
 * Renewal case drawer: how the renewal is extended (on acceptance or on payment) and, once a renewal contract exists, how much of it
 * has been paid. A case in AWAITING_PAYMENT becomes WON when the renewal contract is fully paid.
 */
export function RenewalPaymentCard({ c }: { c: RenewalCase }) {
  const { t } = useTranslation();
  if (!c.extendOn) return null;
  const tracking = c.extendOn === 'PAYMENT';
  const status = c.paymentStatus ?? 'NONE';
  return (
    <Card title={t('supportX.renewalPayment.title')}>
      <div className="mb-3 flex flex-wrap items-center gap-2" data-testid="renewal-payment">
        <Badge tone="neutral">{tx(`supportX.renewalPayment.extendOn.${c.extendOn}`)}</Badge>
        {c.renewalContractId && <Badge tone={paymentTone[status]}>{tx(`supportX.renewalPayment.status.${status}`)}</Badge>}
      </div>
      {c.renewalContractId ? (
        <InfoGrid cols={3} items={[
          { label: t('supportX.renewalPayment.contractTotal'), value: c.renewalContractTotal != null ? formatMoney(c.renewalContractTotal, c.currency) : '—' },
          { label: t('supportX.renewalPayment.paid'), value: formatMoney(c.paidAmount ?? 0, c.currency) },
          { label: t('supportX.renewalPayment.installments'), value: c.installmentCount ? t('supportX.renewalPayment.installmentsValue', { paid: c.paidInstallmentCount ?? 0, total: c.installmentCount }) : '—' },
          { label: t('supportX.renewalPayment.nextDue'), value: formatDate(c.nextDueDate) },
          { label: t('supportX.renewalPayment.acceptedAt'), value: formatDateTime(c.acceptedAt) },
        ]} />
      ) : c.status === 'AWAITING_PAYMENT' ? <p className="text-sm text-slate-600">{t('supportX.renewalPayment.noContract')}</p> : null}
      <p className="mt-3 text-xs text-slate-500">{tracking ? t('supportX.renewalPayment.paymentHint') : t('supportX.renewalPayment.acceptanceHint')}</p>
    </Card>
  );
}

/** Settings tab: when an accepted renewal extends the term (applies to cases opened afterwards). */
export function RenewalExtensionSetting() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const q = useApiQuery<RenewalExtension>(['renewals', 'settings', 'extension'], 'renewals/settings/extension');
  const [mode, setMode] = useState<ExtendOn>('PAYMENT');
  useEffect(() => { if (q.data?.extendOn) setMode(q.data.extendOn); }, [q.data]);
  const editable = can(P.SettingsManage);
  const save = useApiMutation({
    fn: () => api.put<RenewalExtension>('renewals/settings/extension', { extendOn: mode }),
    invalidate: [['renewals', 'settings', 'extension']], success: t('renewals.done.settingsSaved'),
  });
  return (
    <Card title={t('supportX.renewalPayment.settingTitle')} className="mt-4">
      <QueryView query={q}>
        {() => (
          <div className="max-w-xl space-y-3" data-testid="renewal-extend-on">
            <p className="text-sm text-slate-600">{t('supportX.renewalPayment.settingHint')}</p>
            <div className="space-y-2">
              {ExtendOnModes.map((m) => (
                <label key={m} className="flex items-start gap-2 text-sm">
                  <input type="radio" name="extendOn" value={m} className="mt-1" checked={mode === m} disabled={!editable} onChange={() => setMode(m)} />
                  <span><span className="font-medium text-slate-800">{tx(`supportX.renewalPayment.extendOn.${m}`)}</span>
                    <span className="block text-xs text-slate-500">{tx(`supportX.renewalPayment.extendOnHint.${m}`)}</span></span>
                </label>
              ))}
            </div>
            {editable
              ? <Button icon={<Save className="h-4 w-4" />} loading={save.isPending} disabled={mode === (q.data?.extendOn ?? 'PAYMENT')} onClick={() => save.mutate()}>{t('supportX.renewalPayment.save')}</Button>
              : <p className="text-xs text-slate-500">{t('renewals.settings.readonly')}</p>}
          </div>
        )}
      </QueryView>
    </Card>
  );
}
