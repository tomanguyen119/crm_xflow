import { useState } from 'react';
import { ArrowDown, ArrowUp, History, Plus, Sparkles, Trash2 } from 'lucide-react';
import clsx from 'clsx';
import { useTranslation } from 'react-i18next';
import { formatDate, formatDateTime } from '@/lib/format';
import { useApiQuery } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import {
  checklistDone, historyValueKind, isHistoryField, MAX_CHECKLIST_ITEMS, MAX_COLLABORATORS, type ChecklistItem, type TaskHistoryEntry,
} from '@/lib/projectTasks';
import type { ProjectMember, StaffSuggestion } from '@/types/delivery';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, Input, Select } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';

/** Single project member (team roles only). Keeps showing a stored id that is no longer a member. */
export function MemberSelect({ members, value, onChange, id, invalid }: { members: ProjectMember[]; value: number | null; onChange: (v: number | null) => void; id?: string; invalid?: boolean }) {
  const { t } = useTranslation();
  const missing = value != null && !members.some((m) => m.userId === value);
  return (
    <Select id={id} invalid={invalid} value={value ?? ''} onChange={(e) => onChange(e.target.value ? Number(e.target.value) : null)}>
      <option value="">{t('projectTasks.nobody')}</option>
      {missing && <option value={value!}>{t('projectTasks.formerMember', { id: value })}</option>}
      {members.map((m) => <option key={m.userId} value={m.userId}>{m.fullName}</option>)}
    </Select>
  );
}

/** Collaborators = several project members (checkboxes). */
export function CollaboratorsPicker({ members, value, onChange, exclude }: { members: ProjectMember[]; value: number[]; onChange: (ids: number[]) => void; exclude?: number | null }) {
  const { t } = useTranslation();
  const former = value.filter((id) => !members.some((m) => m.userId === id));
  const options = members.filter((m) => m.userId !== exclude);
  const toggle = (id: number, on: boolean) => onChange(on ? [...value, id] : value.filter((x) => x !== id));
  if (options.length === 0 && former.length === 0) return <p className="text-sm text-slate-500">{t('projectTasks.noTeam')}</p>;
  return (
    <div className="flex flex-wrap gap-x-4 gap-y-1.5" role="group" aria-label={t('projectTasks.collaborators')}>
      {options.map((m) => (
        <Checkbox key={m.userId} label={m.fullName} checked={value.includes(m.userId)}
          disabled={!value.includes(m.userId) && value.length >= MAX_COLLABORATORS} onChange={(e) => toggle(m.userId, e.target.checked)} />
      ))}
      {former.map((id) => <Checkbox key={id} label={t('projectTasks.formerMember', { id })} checked onChange={() => toggle(id, false)} />)}
    </div>
  );
}

/**
 * Checklist of a task. mode "edit" (project manager): add / rename / reorder / remove items and tick them;
 * mode "toggle" (people working on the task): tick items only — the server refuses other changes from them.
 */
export function ChecklistEditor({ items, onChange, mode = 'edit', error }: { items: ChecklistItem[]; onChange: (items: ChecklistItem[]) => void; mode?: 'edit' | 'toggle'; error?: string }) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState('');
  const { done, total } = checklistDone(items);
  const set = (idx: number, patch: Partial<ChecklistItem>) => onChange(items.map((x, i) => (i === idx ? { ...x, ...patch } : x)));
  const move = (idx: number, dir: -1 | 1) => {
    const j = idx + dir;
    if (j < 0 || j >= items.length) return;
    const next = [...items];
    [next[idx], next[j]] = [next[j], next[idx]];
    onChange(next);
  };
  const add = () => { if (draft.trim() && items.length < MAX_CHECKLIST_ITEMS) { onChange([...items, { text: draft.trim(), done: false }]); setDraft(''); } };
  return (
    <div className="space-y-2" data-testid="checklist-editor">
      {total > 0 && <div className="text-xs text-slate-500">{t('projectTasks.checklistProgress', { done, total })}</div>}
      {total === 0 && mode === 'toggle' && <p className="text-sm text-slate-500">{t('projectTasks.checklistEmpty')}</p>}
      <ul className="space-y-1.5">
        {items.map((it, idx) => (
          <li key={idx} className="flex items-center gap-2">
            <input type="checkbox" className="h-4 w-4 rounded border-slate-300 text-brand-700" checked={it.done} aria-label={it.text || t('projectTasks.checklistItem')}
              onChange={(e) => set(idx, { done: e.target.checked })} />
            {mode === 'edit' ? (
              <>
                <Input value={it.text} aria-label={t('projectTasks.checklistItem')} onChange={(e) => set(idx, { text: e.target.value })} className={clsx(it.done && 'line-through text-slate-400')} />
                <Button size="sm" variant="ghost" icon={<ArrowUp className="h-4 w-4" />} aria-label={t('projectTasks.moveUp')} disabled={idx === 0} onClick={() => move(idx, -1)} />
                <Button size="sm" variant="ghost" icon={<ArrowDown className="h-4 w-4" />} aria-label={t('projectTasks.moveDown')} disabled={idx === items.length - 1} onClick={() => move(idx, 1)} />
                <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} aria-label={t('common.delete')} onClick={() => onChange(items.filter((_, i) => i !== idx))} />
              </>
            ) : (
              <span className={clsx('text-sm', it.done && 'line-through text-slate-400')}>{it.text}</span>
            )}
          </li>
        ))}
      </ul>
      {mode === 'edit' && (
        <div className="flex gap-2">
          <Input value={draft} placeholder={t('projectTasks.checklistNewItem')} aria-label={t('projectTasks.checklistNewItem')} onChange={(e) => setDraft(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); add(); } }} />
          <Button variant="secondary" icon={<Plus className="h-4 w-4" />} disabled={!draft.trim() || items.length >= MAX_CHECKLIST_ITEMS} onClick={add}>{t('projectTasks.checklistAdd')}</Button>
        </div>
      )}
      {error && <p className="text-xs text-red-600" role="alert">{error}</p>}
    </div>
  );
}

/** Ranked staff for the task's skill, boosted by the project's product line, with each person's current workload. */
export function StaffSuggestDialog({ open, onClose, projectId, skillCode, onPick }: { open: boolean; onClose: () => void; projectId: number; skillCode: string; onPick: (userId: number) => void }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const [lineOnly, setLineOnly] = useState(false);
  const q = useApiQuery<StaffSuggestion[]>(['projects', projectId, 'task-suggestions', skillCode, lineOnly], open && skillCode ? 'projects/staff-suggestions' : null,
    { skillCode, minLevel: 1, projectId, productLineOnly: lineOnly });
  const line = q.data?.[0]?.productLine;
  return (
    <Modal open={open} onClose={onClose} size="xl" title={t('projectTasks.suggestTitle', { skill: skillCode })}
      footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-slate-600">{t('projectTasks.suggestHint')}</p>
        <Checkbox label={t('projectTasks.productLineOnly')} checked={lineOnly} onChange={(e) => setLineOnly(e.target.checked)} />
      </div>
      <DataTable<StaffSuggestion> rows={q.data} loading={q.isLoading} error={q.error} onRetry={() => void q.refetch()} rowKey={(s) => s.userId}
        empty={<EmptyState message={t('projectTasks.suggestEmpty')} />}
        onRowClick={(s) => { onPick(s.userId); onClose(); }} columns={[
          { key: 'fullName', header: t('projects.member'), render: (s) => (
            <div className="flex flex-wrap items-center gap-1.5"><span className="font-medium">{s.fullName}</span>{s.isProjectMember && <Badge tone="brand">{t('projectTasks.inProject')}</Badge>}</div>
          ) },
          { key: 'skillLevel', header: t('skills.level'), align: 'center', render: (s) => `${s.skillLevel}/5` },
          { key: 'line', header: line ? label('productLine', line) : t('projects.productLine'), align: 'center',
            render: (s) => (s.productLineLevel ? `${s.productLineLevel}/5` : '—') },
          { key: 'openTasks', header: t('projects.openTasks'), align: 'right', render: (s) => (
            <span>{s.openTasks}{s.overdueTasks ? <span className="ml-1 text-red-600">({t('projectTasks.overdueCount', { count: s.overdueTasks })})</span> : null}</span>
          ) },
          { key: 'activeProjects', header: t('projects.activeProjects'), align: 'right' },
          { key: 'allocationPercent', header: t('projectTasks.allocation'), align: 'right', render: (s) => (
            <span className={clsx((s.allocationPercent ?? 0) > 100 && 'font-semibold text-red-600')}>{s.allocationPercent ?? 0}%</span>
          ) },
          { key: 'score', header: t('projects.score'), align: 'right' },
          { key: 'pick', header: '', align: 'right', render: (s) => <Button size="sm" variant="secondary" onClick={(e) => { e.stopPropagation(); onPick(s.userId); onClose(); }}>{t('projectTasks.pick')}</Button> },
        ]} />
    </Modal>
  );
}

export function SuggestAssigneeButton({ projectId, skillCode, onPick }: { projectId: number; skillCode: string; onPick: (userId: number) => void }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const skill = skillCode.trim();
  return (
    <>
      <Button size="sm" variant="secondary" icon={<Sparkles className="h-4 w-4" />} disabled={!skill} title={skill ? undefined : t('projectTasks.suggestNeedsSkill')}
        onClick={() => setOpen(true)}>{t('projectTasks.suggest')}</Button>
      {open && <StaffSuggestDialog open onClose={() => setOpen(false)} projectId={projectId} skillCode={skill} onPick={onPick} />}
    </>
  );
}

/** Field-level change history of a task (GET projects/{id}/tasks/{taskId}/history). */
export function TaskHistoryList({ projectId, taskId }: { projectId: number; taskId: number }) {
  const { t } = useTranslation();
  const label = useEnumLabel();
  const q = useApiQuery<TaskHistoryEntry[]>(['projects', projectId, 'tasks', taskId, 'history'], `projects/${projectId}/tasks/${taskId}/history`);
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  if (q.data.length === 0) return <EmptyState message={t('projectTasks.historyEmpty')} />;
  const show = (field: string | null | undefined, v: string | null | undefined) => {
    if (v === null || v === undefined || v === '') return <span className="text-slate-400">{t('projectTasks.emptyValue')}</span>;
    switch (historyValueKind(field)) {
      case 'status': return label('projectTaskStatus', v);
      case 'priority': return label('priority', v);
      case 'approvalType': return label('approvalType', v);
      case 'bool': return v === 'true' ? t('common.yes') : t('common.no');
      case 'date': return formatDate(v);
      case 'percent': return `${v}%`;
      default: return v;
    }
  };
  const actionLabel = (a: string) => (['CREATE', 'UPDATE', 'PROGRESS', 'DELETE'].includes(a) ? t(`projectTasks.historyAction.${a as 'CREATE'}`) : a);
  return (
    <ol className="space-y-2" data-testid="task-history">
      {q.data.map((h) => (
        <li key={h.id} className="rounded-lg border border-slate-200 px-3 py-2 text-sm">
          <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-slate-500">
            <span><span className="font-medium text-slate-700">{h.changedByName ?? t('projectTasks.system')}</span> · {actionLabel(h.action)}</span>
            <span>{formatDateTime(h.changedAt)}</span>
          </div>
          {h.field ? (
            <div className="mt-1">
              <span className="font-medium">{isHistoryField(h.field) ? t(`projectTasks.fields.${h.field}`) : h.field}</span>
              {': '}
              {h.action === 'CREATE' ? show(h.field, h.newValue) : <><span className="text-slate-500 line-through decoration-slate-300">{show(h.field, h.oldValue)}</span>{' → '}<span>{show(h.field, h.newValue)}</span></>}
            </div>
          ) : h.newValue ? <div className="mt-1">{h.newValue}</div> : null}
        </li>
      ))}
    </ol>
  );
}

export function TaskHistoryDialog({ projectId, task, onClose }: { projectId: number; task: { id: number; title: string } | null; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Modal open={!!task} onClose={onClose} size="lg" title={<span className="flex items-center gap-2"><History className="h-4 w-4" />{t('projectTasks.historyTitle', { title: task?.title ?? '' })}</span>}
      footer={<Button variant="secondary" onClick={onClose}>{t('common.close')}</Button>}>
      {task && <TaskHistoryList projectId={projectId} taskId={task.id} />}
    </Modal>
  );
}
