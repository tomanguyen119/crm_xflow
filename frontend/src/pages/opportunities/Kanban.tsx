import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { DndContext, PointerSensor, useDraggable, useDroppable, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { api, type QueryParams } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { OpportunityStages } from '@/lib/codes';
import { errorMessage } from '@/lib/errors';
import { checkStageChange, isClosedStage } from '@/lib/opportunities';
import { formatDate, formatMoney } from '@/lib/format';
import { enumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import { useToast } from '@/lib/toast';
import type { Opportunity } from '@/types/models';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { StageDialog, type StageChange } from './StageDialog';

export interface PipelineColumn { stage: string; count: number; totalValue: number; weightedValue: number; items: Opportunity[] }

function Card({ o, draggable }: { o: Opportunity; draggable: boolean }) {
  const nav = useNavigate();
  const { attributes, listeners, setNodeRef, transform, isDragging } = useDraggable({ id: o.id, data: { stage: o.stage }, disabled: !draggable });
  const style = transform ? { transform: `translate3d(${transform.x}px, ${transform.y}px, 0)` } : undefined;
  return (
    <div
      ref={setNodeRef}
      style={style}
      {...listeners}
      {...attributes}
      onClick={() => !isDragging && nav(`/opportunities/${o.id}`)}
      className={clsx('cursor-pointer rounded-lg border border-slate-200 bg-white p-2.5 text-sm shadow-sm hover:border-brand-300', isDragging && 'z-50 rotate-1 opacity-80 shadow-lg')}
      data-testid={`opp-card-${o.id}`}
    >
      <div className="font-medium text-slate-800">{o.name}</div>
      <div className="truncate text-xs text-slate-500">{o.customerName ?? `#${o.customerId}`}</div>
      <div className="mt-1 flex items-center justify-between text-xs">
        <span className="font-semibold tabular-nums text-brand-800">{formatMoney(o.estimatedValue, o.currency)}</span>
        <span className="text-slate-400">{formatDate(o.expectedCloseDate)}</span>
      </div>
    </div>
  );
}

function Column({ col, canDrag, canReopen }: { col: PipelineColumn; canDrag: boolean; canReopen: boolean }) {
  const { t } = useTranslation();
  const { setNodeRef, isOver } = useDroppable({ id: col.stage });
  const tone = col.stage === 'WON' ? 'border-t-accent-500' : col.stage === 'LOST' ? 'border-t-slate-400' : 'border-t-brand-600';
  return (
    <div ref={setNodeRef} data-testid="kanban-column" className={clsx('flex w-64 shrink-0 flex-col rounded-xl border border-t-4 border-slate-200 bg-slate-100/70', tone, isOver && 'ring-2 ring-brand-400')}>
      <div className="px-3 py-2">
        <div className="flex items-center justify-between">
          <span className="text-sm font-semibold text-slate-800">{enumLabel('stage', col.stage)}</span>
          <span className="rounded-full bg-white px-2 text-xs text-slate-600">{col.count}</span>
        </div>
        <div className="mt-0.5 text-xs tabular-nums text-slate-600">{formatMoney(col.totalValue)}</div>
        <div className="text-[11px] tabular-nums text-slate-400">{t('opportunities.weighted')}: {formatMoney(col.weightedValue)}</div>
      </div>
      <div className="flex min-h-[120px] flex-1 flex-col gap-2 overflow-y-auto px-2 pb-2">
        {col.items.length === 0 ? <div className="mt-4 text-center text-xs text-slate-400">{t('opportunities.emptyColumn')}</div> : col.items.map((o) => <Card key={o.id} o={o} draggable={canDrag && (!isClosedStage(o.stage) || canReopen)} />)}
      </div>
    </div>
  );
}

/** Ensures all 12 stages are present, in pipeline order. */
export function normalizePipeline(cols: PipelineColumn[]): PipelineColumn[] {
  return OpportunityStages.map((s) => cols.find((c) => c.stage === s) ?? { stage: s, count: 0, totalValue: 0, weightedValue: 0, items: [] });
}

export function Kanban({ filters }: { filters: QueryParams }) {
  const qc = useQueryClient();
  const toast = useToast();
  const { t } = useTranslation();
  const { can } = useAuth();
  const key = ['opportunities', 'pipeline', filters];
  const q = useQuery({ queryKey: key, queryFn: () => api.get<PipelineColumn[]>('opportunities/pipeline', filters).then(normalizePipeline) });
  const [pending, setPending] = useState<{ id: number; from: string; to: string } | null>(null);
  const [saving, setSaving] = useState(false);
  const canReopen = can(P.OpportunitiesReopen);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }));

  const move = async (id: number, from: string, change: StageChange) => {
    const prev = qc.getQueryData<PipelineColumn[]>(key);
    if (prev) {
      // optimistic move
      const item = prev.find((c) => c.stage === from)?.items.find((i) => i.id === id);
      if (item) {
        qc.setQueryData<PipelineColumn[]>(key, prev.map((c) => {
          if (c.stage === from) return { ...c, count: c.count - 1, totalValue: c.totalValue - item.estimatedValue, items: c.items.filter((i) => i.id !== id) };
          if (c.stage === change.stage) return { ...c, count: c.count + 1, totalValue: c.totalValue + item.estimatedValue, items: [{ ...item, stage: change.stage }, ...c.items] };
          return c;
        }));
      }
    }
    setSaving(true);
    try {
      await api.post(`opportunities/${id}/stage`, change);
      toast.success(t('opportunities.stageChanged'));
    } catch (e) {
      if (prev) qc.setQueryData(key, prev);
      toast.error(errorMessage(e));
    } finally {
      setSaving(false);
      setPending(null);
      void qc.invalidateQueries({ queryKey: ['opportunities'] });
    }
  };

  const onDragEnd = (e: DragEndEvent) => {
    const to = e.over?.id as string | undefined;
    const from = e.active.data.current?.stage as string | undefined;
    if (!to || !from || to === from) return;
    const id = Number(e.active.id);
    const check = checkStageChange(from, to, canReopen);
    if (!check.allowed) {
      if (check.reason === 'reopen_forbidden') toast.error(t('opportunities.reopenForbidden'));
      return;
    }
    // closing asks the win/loss reason, reopening asks the reopen reason (note)
    if (check.needsWinLossReason || check.reopen) setPending({ id, from, to });
    else void move(id, from, { stage: to });
  };

  if (q.isLoading) return <LoadingState />;
  if (q.error) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  return (
    <>
      <DndContext sensors={sensors} onDragEnd={onDragEnd}>
        <div className="flex gap-3 overflow-x-auto pb-3" data-testid="kanban">
          {(q.data ?? []).map((col) => <Column key={col.stage} col={col} canDrag={can(P.OpportunitiesUpdate)} canReopen={canReopen} />)}
        </div>
      </DndContext>
      <StageDialog open={!!pending} fixedStage={pending?.to} currentStage={pending?.from} canReopen={canReopen} onClose={() => setPending(null)} loading={saving} onSubmit={(c) => pending && void move(pending.id, pending.from, c)} />
    </>
  );
}
