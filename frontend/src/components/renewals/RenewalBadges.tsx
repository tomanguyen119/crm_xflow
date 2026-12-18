import { useTranslation } from 'react-i18next';
import { caseTone, daysTone, type RenewalStatus } from '@/lib/renewals';
import { Badge } from '@/components/ui/Badge';

/** "12 days left" / "Ends today" / "3 days overdue", coloured by urgency. */
export function DaysBadge({ days }: { days: number }) {
  const { t } = useTranslation();
  const text = days > 0 ? t('renewals.daysLeft', { count: days }) : days === 0 ? t('renewals.dueToday') : t('renewals.expiredDays', { count: -days });
  return <Badge tone={daysTone(days)}>{text}</Badge>;
}

export function CaseStatusBadge({ status }: { status: RenewalStatus | null | undefined }) {
  const { t } = useTranslation();
  if (!status) return <Badge tone="neutral">{t('renewals.noCase')}</Badge>;
  return <Badge tone={caseTone[status]}>{t(`renewals.status.${status}`)}</Badge>;
}
