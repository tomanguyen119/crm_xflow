import { ShieldCheck } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { useApiMutation } from '@/lib/hooks';
import { tx } from '@/lib/i18n-helpers';
import type { EnrichmentLog } from '@/lib/nurture';
import { P } from '@/lib/permissions';
import { Badge, type Tone } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';

/** Enrichment log steps written by the lead engine after the intake transaction (LeadEngineSteps). */
export const COMPANY_CHECK_STEPS = ['REGISTRY_CHECK', 'WEBSITE_ANALYSIS'] as const;

const outcomeTone: Record<string, Tone> = { VERIFIED: 'success', ANALYSED: 'success', FILLED: 'info', NOT_FOUND: 'warning', NOT_VERIFIED: 'warning', SKIPPED: 'neutral', ERROR: 'danger' };

/** Label of an enrichment step: intake steps (leadNurture) first, then the lead engine's steps. */
export const enrichStepLabel = (step: string) =>
  tx(`leadNurture.enrichStep.${step}`, { defaultValue: tx(`leadEngineX.enrichStep.${step}`, { defaultValue: step }) });

/** Value line of a company check entry: the outcome (VERIFIED, SKIPPED...) and the value found. */
export function CompanyCheckLine({ e }: { e: EnrichmentLog }) {
  const outcome = e.oldValue ?? '';
  return (
    <div className="flex flex-wrap items-center gap-1 text-xs text-slate-600" data-testid="company-check-line">
      <Badge tone={outcomeTone[outcome] ?? 'neutral'}>{tx(`leadEngineX.outcome.${outcome}`, { defaultValue: outcome })}</Badge>
      {e.field && <span className="text-slate-500">{tx(`leadEngineX.field.${e.field}`, { defaultValue: tx(`leadNurture.mergeField.${e.field}`, { defaultValue: e.field }) })}:</span>}
      {e.newValue && <span>{e.newValue}</span>}
    </div>
  );
}

/** Runs the company check again (business register + company website); needs leads.update. */
export function CompanyCheckButton({ leadId }: { leadId: number }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const run = useApiMutation({
    fn: () => api.post(`leads/${leadId}/company-check`),
    invalidate: [['leads', leadId, 'enrichment'], ['leads', leadId]],
    success: t('leadEngineX.companyCheck.done'),
  });
  if (!can(P.LeadsUpdate)) return null;
  return (
    <Button size="sm" variant="secondary" icon={<ShieldCheck className="h-4 w-4" />} loading={run.isPending} onClick={() => run.mutate()} data-testid="company-check">
      {t('leadEngineX.companyCheck.run')}
    </Button>
  );
}
