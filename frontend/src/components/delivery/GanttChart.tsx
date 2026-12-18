import { useMemo, useState } from 'react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { ganttLayout, todayIndex } from '@/lib/delivery';
import { formatDate } from '@/lib/format';
import { useEnumLabel } from '@/lib/i18n-helpers';
import type { GanttData } from '@/types/delivery';
import { Badge } from '@/components/ui/Badge';
import { EmptyState } from '@/components/ui/states';

const ROW = 34;
const HEADER = 44;
const ZOOM = { day: 28, week: 12, month: 4 } as const;
type Zoom = keyof typeof ZOOM;
const DAY = 86_400_000;

function dateOf(day: number) { return new Date(day * DAY); }

/** Gantt chart: planned bars with progress, baseline ghost bars, critical path, delays, milestones, dependency arrows and a today line. */
export function GanttChart({ data }: { data: GanttData }) {
  const { t, i18n } = useTranslation();
  const label = useEnumLabel();
  const [zoom, setZoom] = useState<Zoom>('week');
  const w = ZOOM[zoom];
  const { rows, minDay, maxDay } = useMemo(() => ganttLayout(data.bars), [data.bars]);
  const today = todayIndex();
  const from = Math.min(minDay, today) - 2;
  const to = Math.max(maxDay, today) + 3;
  const width = (to - from + 1) * w;
  const x = (day: number) => (day - from) * w;
  const rowIndex = useMemo(() => new Map(rows.map((r, i) => [r.bar.id, i])), [rows]);

  const months = useMemo(() => {
    const out: { left: number; width: number; text: string }[] = [];
    let d = from;
    while (d <= to) {
      const dt = dateOf(d);
      const next = Date.UTC(dt.getUTCFullYear(), dt.getUTCMonth() + 1, 1) / DAY;
      const end = Math.min(next - 1, to);
      out.push({ left: (d - from) * w, width: (end - d + 1) * w, text: new Intl.DateTimeFormat(i18n.language === 'en' ? 'en-GB' : 'vi-VN', { month: 'short', year: 'numeric', timeZone: 'UTC' }).format(dt) });
      d = next;
    }
    return out;
  }, [from, to, w, i18n.language]);

  if (rows.length === 0) return <EmptyState message={t('projects.noBars')} />;
  const height = rows.length * ROW;

  return (
    <div data-testid="gantt">
      <div className="mb-3 flex flex-wrap items-center gap-3 text-xs text-slate-600">
        <span className="flex items-center gap-1"><span className="inline-block h-2.5 w-5 rounded bg-brand-500" />{t('projects.tabGantt')}</span>
        <span className="flex items-center gap-1"><span className="inline-block h-2.5 w-5 rounded bg-red-500" />{t('projects.critical')}</span>
        <span className="flex items-center gap-1"><span className="inline-block h-2.5 w-5 rounded border-2 border-amber-500 bg-white" />{t('projects.delayed')}</span>
        <span className="flex items-center gap-1"><span className="inline-block h-1 w-5 rounded bg-slate-400" />{t('projects.baseline')}</span>
        <span className="flex items-center gap-1"><span className="inline-block h-3 w-0.5 bg-accent-500" />{t('projects.today')}</span>
        {data.criticalTaskCount !== undefined && <Badge tone="danger">{t('projects.criticalCount', { count: data.criticalTaskCount })}</Badge>}
        {data.delayedTaskCount !== undefined && <Badge tone="warning">{t('projects.delayedCount', { count: data.delayedTaskCount })}</Badge>}
        {data.projectEnd && <span>{t('projects.projectEnd')}: <b>{formatDate(data.projectEnd)}</b></span>}
        {data.baselineEnd && <span>{t('projects.baselineEnd')}: <b>{formatDate(data.baselineEnd)}</b></span>}
        <div className="ml-auto inline-flex overflow-hidden rounded-md border border-slate-200">
          {(Object.keys(ZOOM) as Zoom[]).map((z) => (
            <button key={z} type="button" onClick={() => setZoom(z)} className={clsx('px-2 py-1', zoom === z ? 'bg-brand-700 text-white' : 'bg-white hover:bg-slate-50')}>{t(`gantt.${z}` as const)}</button>
          ))}
        </div>
      </div>
      <div className="flex overflow-hidden rounded-lg border border-slate-200">
        <div className="w-64 shrink-0 border-r border-slate-200 bg-slate-50">
          <div style={{ height: HEADER }} className="border-b border-slate-200 px-3 py-2 text-xs font-semibold uppercase text-slate-500">{t('projects.taskTitle')}</div>
          {rows.map((r) => (
            <div key={r.bar.id} style={{ height: ROW, paddingLeft: 12 + r.depth * 14 }} className="flex items-center gap-1 truncate border-b border-slate-100 pr-2 text-xs" title={r.bar.title}>
              <span className={clsx('truncate', r.depth === 0 && 'font-semibold', r.bar.isCritical && 'text-red-700')}>{r.bar.title}</span>
            </div>
          ))}
        </div>
        <div className="flex-1 overflow-x-auto">
          <div style={{ width, position: 'relative' }}>
            <div style={{ height: HEADER }} className="relative border-b border-slate-200 bg-slate-50 text-[10px] text-slate-500">
              {months.map((m) => <div key={m.left} style={{ left: m.left, width: m.width }} className="absolute top-0 h-5 truncate border-l border-slate-200 px-1 font-medium">{m.text}</div>)}
              {zoom !== 'month' && Array.from({ length: to - from + 1 }, (_, i) => from + i).filter((d) => zoom === 'day' || dateOf(d).getUTCDay() === 1).map((d) => (
                <div key={d} style={{ left: x(d), width: zoom === 'day' ? w : w * 7 }} className="absolute top-5 h-5 border-l border-slate-200 px-0.5">{dateOf(d).getUTCDate()}</div>
              ))}
            </div>
            <div style={{ height }} className="relative">
              {rows.map((r, i) => <div key={r.bar.id} style={{ top: i * ROW, height: ROW }} className={clsx('absolute inset-x-0 border-b border-slate-100', i % 2 && 'bg-slate-50/50')} />)}
              {zoom === 'day' && Array.from({ length: to - from + 1 }, (_, i) => from + i).filter((d) => [0, 6].includes(dateOf(d).getUTCDay())).map((d) => (
                <div key={d} style={{ left: x(d), width: w, height }} className="absolute top-0 bg-slate-100/60" />
              ))}
              <div style={{ left: x(today) + w / 2, height }} className="absolute top-0 w-0.5 bg-accent-500" title={t('projects.today')} />
              <svg width={width} height={height} className="pointer-events-none absolute left-0 top-0" aria-hidden>
                <defs>
                  <marker id="gantt-arrow" markerWidth="6" markerHeight="6" refX="5" refY="3" orient="auto"><path d="M0,0 L6,3 L0,6 z" fill="#64748b" /></marker>
                  <marker id="gantt-arrow-crit" markerWidth="6" markerHeight="6" refX="5" refY="3" orient="auto"><path d="M0,0 L6,3 L0,6 z" fill="#dc2626" /></marker>
                </defs>
                {data.links.map((l) => {
                  const pi = rowIndex.get(l.predecessorId);
                  const si = rowIndex.get(l.successorId);
                  if (pi === undefined || si === undefined) return null;
                  const p = rows[pi];
                  const s = rows[si];
                  const fromEnd = l.type === 'FS' || l.type === 'FF';
                  const toEnd = l.type === 'FF' || l.type === 'SF';
                  const x1 = fromEnd ? x(p.endDay + 1) : x(p.startDay);
                  const x2 = toEnd ? x(s.endDay + 1) : x(s.startDay);
                  const y1 = pi * ROW + ROW / 2;
                  const y2 = si * ROW + ROW / 2;
                  const crit = p.bar.isCritical && s.bar.isCritical;
                  const mid = x1 + 6;
                  return <path key={`${l.predecessorId}-${l.successorId}`} d={`M${x1},${y1} H${mid} V${y2} H${x2 - 1}`} fill="none" stroke={crit ? '#dc2626' : '#64748b'} strokeWidth={crit ? 1.5 : 1} markerEnd={`url(#${crit ? 'gantt-arrow-crit' : 'gantt-arrow'})`} />;
                })}
              </svg>
              {rows.map((r, i) => {
                const b = r.bar;
                const tip = `${b.title}\n${formatDate(b.start)} → ${formatDate(b.end)} · ${b.progress}% · ${label('projectTaskStatus', b.status)}${b.assigneeName ? ` · ${b.assigneeName}` : ''}${b.baselineEnd ? `\n${t('projects.baseline')}: ${formatDate(b.baselineStart)} → ${formatDate(b.baselineEnd)}` : ''}\n${t('projects.float', { days: b.totalFloatDays })}`;
                const top = i * ROW;
                return (
                  <div key={b.id}>
                    {r.baselineStartDay !== null && r.baselineEndDay !== null && (
                      <div style={{ left: x(r.baselineStartDay), width: Math.max((r.baselineEndDay - r.baselineStartDay + 1) * w, 3), top: top + ROW - 9 }} className="absolute h-1 rounded bg-slate-400/70" />
                    )}
                    {b.isMilestone ? (
                      <div title={tip} style={{ left: x(r.startDay) + w / 2 - 7, top: top + 9 }} className={clsx('absolute h-3.5 w-3.5 rotate-45', b.isCritical ? 'bg-red-600' : 'bg-brand-700', b.isDelayed && 'ring-2 ring-amber-500')} data-testid="gantt-milestone" />
                    ) : (
                      <div title={tip} style={{ left: x(r.startDay), width: Math.max((r.endDay - r.startDay + 1) * w, 4), top: top + 7 }}
                        className={clsx('absolute h-4 overflow-hidden rounded', b.isCritical ? 'bg-red-200' : 'bg-brand-200', b.isDelayed && 'ring-2 ring-amber-500', r.depth === 0 && rows[i + 1]?.depth > 0 && 'h-3')}
                        data-critical={b.isCritical || undefined} data-delayed={b.isDelayed || undefined}>
                        <div style={{ width: `${Math.min(100, Math.max(0, b.progress))}%` }} className={clsx('h-full', b.isCritical ? 'bg-red-500' : 'bg-brand-500')} />
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
