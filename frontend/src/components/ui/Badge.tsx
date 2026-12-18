import clsx from 'clsx';
import type { ReactNode } from 'react';
import { enumLabel, type EnumGroup } from '@/lib/i18n-helpers';

export type Tone = 'neutral' | 'brand' | 'success' | 'warning' | 'danger' | 'info';

const tones: Record<Tone, string> = {
  neutral: 'bg-slate-100 text-slate-700 ring-slate-200',
  brand: 'bg-brand-50 text-brand-800 ring-brand-200',
  success: 'bg-accent-50 text-accent-700 ring-accent-100',
  warning: 'bg-amber-50 text-amber-800 ring-amber-200',
  danger: 'bg-red-50 text-red-700 ring-red-200',
  info: 'bg-sky-50 text-sky-800 ring-sky-200',
};

export function Badge({ tone = 'neutral', children, className }: { tone?: Tone; children: ReactNode; className?: string }) {
  return <span className={clsx('inline-flex items-center whitespace-nowrap rounded-full px-2 py-0.5 text-xs font-medium ring-1 ring-inset', tones[tone], className)}>{children}</span>;
}

const toneByCode: Record<string, Tone> = {
  NEW: 'brand', CONTACTED: 'info', NURTURING: 'info', QUALIFIED: 'success', UNQUALIFIED: 'neutral', CONVERTED: 'success', DUPLICATE: 'neutral',
  HOT: 'danger', WARM: 'warning', COLD: 'info', HIGH: 'danger', MEDIUM: 'warning', LOW: 'neutral',
  WON: 'success', LOST: 'danger', PROSPECT: 'brand', ACTIVE: 'success', INACTIVE: 'neutral', CHURNED: 'danger',
  OPEN: 'brand', IN_PROGRESS: 'info', DONE: 'success', CANCELLED: 'neutral',
  DRAFT: 'neutral', PENDING_APPROVAL: 'warning', APPROVED: 'success', REJECTED: 'danger', SENT: 'info', ACCEPTED: 'success', DECLINED: 'danger',
  EXPIRED: 'neutral', SUPERSEDED: 'neutral', PENDING_SIGNATURE: 'warning', SIGNED: 'success', COMPLETED: 'success', LIQUIDATED: 'neutral',
  PENDING: 'warning', PARTIAL: 'info', PAID: 'success', PENDING_CONFIRMATION: 'warning', CONFIRMED: 'success', REFUNDED: 'neutral',
  PROCESSED: 'success', FAILED: 'danger', RECEIVED: 'info', IGNORED: 'neutral', SKIPPED: 'neutral', DEAD: 'danger',
  PAUSED: 'warning', ARCHIVED: 'neutral', RUNNING: 'info', WAITING: 'warning', QUEUED: 'neutral', DELIVERED: 'success', OPENED: 'success',
  CLICKED: 'success', BOUNCED: 'danger', BLOCKED: 'danger', CLEAN: 'success', INFECTED: 'danger', ERROR: 'danger',
  GREEN: 'success', AMBER: 'warning', RED: 'danger', TODO: 'neutral', WAITING_CUSTOMER: 'warning', IN_REVIEW: 'info', SUBMITTED: 'brand',
  NEEDS_INFO: 'warning', VALID: 'success', CRITICAL: 'danger', ACKNOWLEDGED: 'brand', ANALYZING: 'info', WAITING_TEST: 'info', RESOLVED: 'success',
  WAITING_CONFIRMATION: 'warning', CLOSED: 'neutral', ESTIMATED: 'info', QUOTED: 'info', PUBLISHED: 'success', IN_SCOPE: 'success',
  SCHEDULED: 'info', PROPOSED: 'warning', EXECUTED: 'success', SENDING: 'brand',
  BILLABLE: 'warning', OUT_OF_SCOPE: 'danger', UNDECIDED: 'neutral', ON_HOLD: 'warning', WARRANTY: 'success', GO_LIVE: 'success', KICKOFF: 'brand',
};

export function StatusBadge({ group, code }: { group: EnumGroup; code: string | null | undefined }) {
  if (!code) return <span className="text-slate-400">—</span>;
  return <Badge tone={toneByCode[code] ?? 'neutral'}>{enumLabel(group, code)}</Badge>;
}

export function GradeBadge({ grade, score }: { grade?: string | null; score?: number | null }) {
  if (!grade && (score === null || score === undefined)) return <span className="text-slate-400">—</span>;
  return (
    <Badge tone={toneByCode[grade ?? ''] ?? 'neutral'}>
      {score ?? '—'}
      {grade ? ` · ${enumLabel('grade', grade)}` : ''}
    </Badge>
  );
}

export function BoolBadge({ value, yes, no }: { value: boolean | null | undefined; yes: ReactNode; no: ReactNode }) {
  return <Badge tone={value ? 'success' : 'neutral'}>{value ? yes : no}</Badge>;
}
