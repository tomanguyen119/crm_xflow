import { useLocation, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Tabs } from '@/components/ui/Tabs';

/** Payments / Refunds switch shown on both list pages. */
export function PaymentsNav() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const { pathname } = useLocation();
  return (
    <Tabs active={pathname.startsWith('/payments/refunds') ? 'refunds' : 'payments'} onChange={(k) => nav(k === 'refunds' ? '/payments/refunds' : '/payments')}
      tabs={[{ key: 'payments', label: t('payments.title') }, { key: 'refunds', label: t('refunds.title') }]} />
  );
}
