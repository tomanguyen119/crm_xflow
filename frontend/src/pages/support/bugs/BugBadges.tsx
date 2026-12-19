import { useTranslation } from 'react-i18next';
import { Badge } from '@/components/ui/Badge';
import { tx } from '@/lib/i18n-helpers';
import { bugTone } from './bugs';

/** Bug status badge; `label` prefixes the status (e.g. "Bug: Đã sửa"). */
export function BugStatusBadge({ status, label }: { status: string | null | undefined; label?: string }) {
  useTranslation();
  if (!status) return <span className="text-slate-400">—</span>;
  const text = tx(`supportX.bugStatus.${status}`);
  return <Badge tone={bugTone(status)}>{label ? `${label}: ${text}` : text}</Badge>;
}
