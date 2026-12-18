import { useLocation, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Tabs } from '@/components/ui/Tabs';

const paths: Record<string, string> = { payments: '/payments', refunds: '/payments/refunds', bank: '/payments/bank-transactions' };

/** Payments / Refunds / Bank transactions switch shown on the list pages. */
export function PaymentsNav() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const { pathname } = useLocation();
  const active = pathname.startsWith('/payments/refunds') ? 'refunds' : pathname.startsWith('/payments/bank-transactions') ? 'bank' : 'payments';
  return (
    <Tabs active={active} onChange={(k) => nav(paths[k] ?? '/payments')}
      tabs={[{ key: 'payments', label: t('payments.title') }, { key: 'refunds', label: t('refunds.title') }, { key: 'bank', label: t('salesDocs.bank.title') }]} />
  );
}
