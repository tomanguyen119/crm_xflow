import { useEffect, useState } from 'react';
import { AlarmClock, CheckCircle2, PauseCircle, XCircle } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { slaState, splitMinutes } from '@/lib/delivery';
import { formatDateTime } from '@/lib/format';

/** Re-renders every 30 s so countdowns stay current. */
export function useNow(intervalMs = 30_000) {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), intervalMs);
    return () => clearInterval(id);
  }, [intervalMs]);
  return now;
}

export function useDuration() {
  const { t } = useTranslation();
  return (minutes: number) => {
    const { d, h, m } = splitMinutes(minutes);
    const parts = [d ? t('sla.d', { n: d }) : '', h ? t('sla.h', { n: h }) : '', !d && (m || !h) ? t('sla.m', { n: m }) : ''].filter(Boolean);
    return parts.join(' ');
  };
}

/** One SLA clock (first response or resolution) with a live countdown and breach flag. */
export function SlaClock({ label, dueAt, doneAt, breached, startedAt, paused, compact }: {
  label?: string; dueAt?: string | null; doneAt?: string | null; breached?: boolean; startedAt?: string | null; paused?: boolean; compact?: boolean;
}) {
  const { t } = useTranslation();
  const now = useNow();
  const dur = useDuration();
  const { state, minutesLeft } = slaState({ dueAt, doneAt, breachedFlag: breached, startedAt, paused, now });
  if (state === 'none') return <span className="text-xs text-slate-400">—</span>;
  const text =
    state === 'met' ? t('tickets.met')
      : state === 'paused' ? t('tickets.paused')
        : state === 'breached' ? (minutesLeft !== null && minutesLeft < 0 && !doneAt ? t('tickets.overdueBy', { time: dur(minutesLeft) }) : t('tickets.breached'))
          : t('tickets.remaining', { time: dur(minutesLeft ?? 0) });
  const Icon = state === 'met' ? CheckCircle2 : state === 'breached' ? XCircle : state === 'paused' ? PauseCircle : AlarmClock;
  return (
    <span title={dueAt ? formatDateTime(dueAt) : undefined} data-sla={state}
      className={clsx('inline-flex items-center gap-1 whitespace-nowrap rounded-full px-2 py-0.5 text-xs font-medium',
        state === 'met' && 'bg-emerald-50 text-emerald-700', state === 'breached' && 'bg-red-50 text-red-700', state === 'warning' && 'bg-amber-50 text-amber-700',
        state === 'ok' && 'bg-slate-100 text-slate-700', state === 'paused' && 'bg-sky-50 text-sky-700')}>
      <Icon className="h-3.5 w-3.5" />
      {label && !compact && <span className="font-normal">{label}:</span>}
      {text}
    </span>
  );
}
