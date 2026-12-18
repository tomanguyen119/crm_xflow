import { useTranslation } from 'react-i18next';
import { Badge } from '@/components/ui/Badge';
import { Select } from '@/components/ui/form';

/** crm.Leads.Qualification, computed by LeadScorer together with the score (backend LeadQualifications). */
export const LEAD_QUALIFICATIONS = ['QUALIFIED', 'UNQUALIFIED'] as const;
type Qualification = (typeof LEAD_QUALIFICATIONS)[number];

const isKnown = (q: string | null | undefined): q is Qualification => !!q && (LEAD_QUALIFICATIONS as readonly string[]).includes(q);

export function QualificationBadge({ value }: { value: string | null | undefined }) {
  const { t } = useTranslation();
  if (!isKnown(value)) return <span className="text-slate-400">—</span>;
  return <span title={t('discoveryUi.qualificationHint')}><Badge tone={value === 'QUALIFIED' ? 'success' : 'neutral'}>{t(`discoveryUi.qualifications.${value}`)}</Badge></span>;
}

export function QualificationSelect({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const { t } = useTranslation();
  return (
    <Select value={value} onChange={(e) => onChange(e.target.value)} aria-label={t('discoveryUi.qualification')}>
      <option value="">{t('common.all')}</option>
      {LEAD_QUALIFICATIONS.map((q) => <option key={q} value={q}>{t(`discoveryUi.qualifications.${q}`)}</option>)}
    </Select>
  );
}
