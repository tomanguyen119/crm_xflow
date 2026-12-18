import { useTranslation } from 'react-i18next';
import { Select } from '@/components/ui/form';

/** Project list group used by dashboard drill-down (backend ProjectListQuery.Bucket). */
export const ProjectBuckets = ['ACTIVE', 'LATE', 'COMPLETED_ON_TIME'] as const;
/** Ticket list group used by dashboard drill-down (backend TicketListQuery.StatusGroup). */
export const TicketGroups = ['PROCESSING', 'SLA_OVERDUE'] as const;

export const PROJECT_DRILL_KEYS = ['status', 'productLine', 'projectManagerId', 'delayedOnly', 'bucket'] as const;
export const TICKET_DRILL_KEYS = ['status', 'priority', 'ticketType', 'assigneeUserId', 'openOnly', 'slaRiskOnly', 'productLine', 'statusGroup'] as const;

export function ProjectBucketSelect({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const { t } = useTranslation();
  return (
    <Select aria-label={t('deliveryDash.bucket')} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">{t('common.all')}</option>
      {ProjectBuckets.map((b) => <option key={b} value={b}>{t(`deliveryDash.buckets.${b}`)}</option>)}
    </Select>
  );
}

export function TicketGroupSelect({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const { t } = useTranslation();
  return (
    <Select aria-label={t('deliveryDash.ticketGroup')} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">{t('common.all')}</option>
      {TicketGroups.map((g) => <option key={g} value={g}>{t(`deliveryDash.ticketGroups.${g}`)}</option>)}
    </Select>
  );
}
