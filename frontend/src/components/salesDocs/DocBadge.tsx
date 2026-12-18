import { useTranslation } from 'react-i18next';
import { tx } from '@/lib/i18n-helpers';
import { Badge, type Tone } from '@/components/ui/Badge';

export type DocStatusKind = 'esign' | 'appendix' | 'proof' | 'bank';

const tones: Record<string, Tone> = {
  SENT: 'info', PARTIALLY_SIGNED: 'info', SIGNED: 'success', DECLINED: 'danger', EXPIRED: 'neutral', CANCELLED: 'neutral', FAILED: 'danger',
  DRAFT: 'neutral', PENDING_APPROVAL: 'warning', APPROVED: 'success', REJECTED: 'danger',
  SUBMITTED: 'warning', RECORDED: 'success',
  UNMATCHED: 'warning', MATCHED: 'success', RESOLVED: 'success', IGNORED: 'neutral',
};

/** Status badge for the sales-document statuses (labels under salesDocs.status.&lt;kind&gt;). */
export function DocBadge({ kind, code }: { kind: DocStatusKind; code: string | null | undefined }) {
  useTranslation(); // re-render on language change
  if (!code) return <span className="text-slate-400">—</span>;
  return <Badge tone={tones[code] ?? 'neutral'}>{tx(`salesDocs.status.${kind}.${code}`, { defaultValue: code })}</Badge>;
}
