import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ApprovalTypes, DependencyTypes, ProjectRoles, ProjectTaskPriorities, ProjectTaskStatuses } from '@/lib/codes';
import { toDateInput } from '@/lib/format';
import { useApiMutation, useApiQuery } from '@/lib/hooks';
import type { ProjectMember, ProjectPhase, ProjectTask, StaffSuggestion } from '@/types/delivery';
import { serverFieldErrors } from '@/lib/errors';
import { checklistError, idsToCsv, parseChecklist, parseIds, serializeChecklist, teamMembers, type ChecklistItem } from '@/lib/projectTasks';
import { Tabs } from '@/components/ui/Tabs';
import { ChecklistEditor, CollaboratorsPicker, MemberSelect, SuggestAssigneeButton, TaskHistoryList } from './ProjectTaskExtras';
import { Button } from '@/components/ui/Button';
import { DataTable } from '@/components/ui/DataTable';
import { Checkbox, EnumSelect, Field, Input, Select, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { UserSelect } from '@/components/shared/pickers';

type Inv = unknown[][];

export function orderTasks(tasks: ProjectTask[]): { task: ProjectTask; depth: number }[] {
  const ids = new Set(tasks.map((x) => x.id));
  const sorted = [...tasks].sort((a, b) => a.sortOrder - b.sortOrder || a.id - b.id);
  const out: { task: ProjectTask; depth: number }[] = [];
  const visit = (parent: number | null, depth: number) => {
    for (const x of sorted.filter((s) => (s.parentTaskId != null && ids.has(s.parentTaskId) ? s.parentTaskId : null) === parent)) {
      out.push({ task: x, depth });
      if (depth < 10) visit(x.id, depth + 1);
    }
  };
  visit(null, 0);
  return out;
}

export function TaskDialog({ open, onClose, projectId, task, phases, tasks, invalidate, members = [] }: {
  open: boolean; onClose: () => void; projectId: number; task: ProjectTask | null; phases: ProjectPhase[]; tasks: ProjectTask[]; invalidate: Inv; members?: ProjectMember[];
}) {
  const { t } = useTranslation();
  const team = teamMembers(members);
  const [view, setView] = useState('details');
  const [collaborators, setCollaborators] = useState<number[]>([]);
  const [checklist, setChecklist] = useState<ChecklistItem[]>([]);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const blank = { title: '', description: '', phaseId: '', parentTaskId: '', skillCode: '', assigneeUserId: null as number | null, reviewerUserId: null as number | null,
    approverUserId: null as number | null, startDate: '', dueDate: '', priority: 'MEDIUM', isMilestone: false, isCustomerVisible: true, requiresCustomerApproval: false,
    approvalType: '', internalNote: '' };
  const [v, setV] = useState(blank);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (!open) return;
    setTouched(false);
    setView('details');
    setServerErrors({});
    setCollaborators(parseIds(task?.collaboratorIdsCsv));
    setChecklist(parseChecklist(task?.checklistJson));
    setV(task ? { title: task.title, description: task.description ?? '', phaseId: task.phaseId ? String(task.phaseId) : '', parentTaskId: task.parentTaskId ? String(task.parentTaskId) : '',
      skillCode: task.skillCode ?? '', assigneeUserId: task.assigneeUserId ?? null, reviewerUserId: task.reviewerUserId ?? null, approverUserId: task.approverUserId ?? null,
      startDate: toDateInput(task.startDate), dueDate: toDateInput(task.dueDate), priority: task.priority, isMilestone: task.isMilestone, isCustomerVisible: task.isCustomerVisible,
      requiresCustomerApproval: task.requiresCustomerApproval, approvalType: task.approvalType ?? '', internalNote: task.internalNote ?? '' } : blank);
  }, [open, task]); // eslint-disable-line react-hooks/exhaustive-deps
  const dateErr = v.startDate && v.dueDate && v.dueDate < v.startDate;
  const save = useApiMutation({
    fn: () => {
      const body = { title: v.title.trim(), description: v.description || null, phaseId: v.phaseId ? Number(v.phaseId) : null, parentTaskId: v.parentTaskId ? Number(v.parentTaskId) : null,
        skillCode: v.skillCode || null, assigneeUserId: v.assigneeUserId, reviewerUserId: v.reviewerUserId, approverUserId: v.approverUserId, collaboratorIdsCsv: idsToCsv(collaborators),
        startDate: v.startDate || null, dueDate: v.dueDate || null, priority: v.priority, isMilestone: v.isMilestone, isCustomerVisible: v.isCustomerVisible,
        requiresCustomerApproval: v.requiresCustomerApproval, approvalType: v.requiresCustomerApproval ? v.approvalType || null : null, checklistJson: serializeChecklist(checklist),
        internalNote: v.internalNote || null, sortOrder: task?.sortOrder ?? null, rowVersion: task?.rowVersion ?? null };
      return task ? api.put(`projects/${projectId}/tasks/${task.id}`, body) : api.post(`projects/${projectId}/tasks`, body);
    },
    invalidate: [...invalidate, ['projects', projectId, 'tasks']],
    onSuccess: onClose,
    onError: (e) => {
      const fields = serverFieldErrors(e, ['approverUserId', 'collaboratorIdsCsv', 'checklistJson', 'assigneeUserId', 'title', 'dueDate']);
      setServerErrors(fields);
      if (Object.keys(fields).length) setView('details');
      return false;
    },
  });
  const checklistErr = checklistError(checklist);
  const invalid = !v.title.trim() || !!dateErr || (v.requiresCustomerApproval && !v.approvalType) || !!checklistErr;
  return (
    <Modal open={open} onClose={onClose} size="lg" title={task ? t('projects.editTask') : t('projects.addTask')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => { setTouched(true); if (!invalid) save.mutate(); }}>{t('common.save')}</Button></>}>
      {task && <Tabs active={view} onChange={setView} tabs={[{ key: 'details', label: t('projectTasks.details') }, { key: 'history', label: t('projectTasks.history') }]} />}
      {view === 'history' && task ? <TaskHistoryList projectId={projectId} taskId={task.id} /> : (
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('projects.taskTitle')} required className="sm:col-span-2" error={touched && !v.title.trim() ? t('validation.required') : undefined}><Input value={v.title} onChange={(e) => setV({ ...v, title: e.target.value })} /></Field>
        <Field label={t('projects.phase')}><Select value={v.phaseId} onChange={(e) => setV({ ...v, phaseId: e.target.value })}><option value="">—</option>{phases.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</Select></Field>
        <Field label={t('projects.parentTask')}><Select value={v.parentTaskId} onChange={(e) => setV({ ...v, parentTaskId: e.target.value })}><option value="">—</option>{tasks.filter((x) => x.id !== task?.id).map((x) => <option key={x.id} value={x.id}>{x.wbsCode ? `${x.wbsCode} ` : ''}{x.title}</option>)}</Select></Field>
        <Field label={t('projects.assignee')} error={serverErrors.assigneeUserId}>
          <div className="flex gap-2">
            <div className="min-w-0 flex-1"><UserSelect value={v.assigneeUserId} onChange={(id) => setV({ ...v, assigneeUserId: id })} /></div>
            <SuggestAssigneeButton projectId={projectId} skillCode={v.skillCode} onPick={(id) => setV({ ...v, assigneeUserId: id })} />
          </div>
        </Field>
        <Field label={t('projects.reviewer')}><UserSelect value={v.reviewerUserId} onChange={(id) => setV({ ...v, reviewerUserId: id })} /></Field>
        <Field label={t('projectTasks.approver')} hint={t('projectTasks.teamOnlyHint')} error={serverErrors.approverUserId}>
          <MemberSelect members={team} value={v.approverUserId} onChange={(id) => { setV({ ...v, approverUserId: id }); setServerErrors({ ...serverErrors, approverUserId: '' }); }} />
        </Field>
        <Field label={t('projects.start')}><Input type="date" value={v.startDate} onChange={(e) => setV({ ...v, startDate: e.target.value })} /></Field>
        <Field label={t('projects.due')} error={touched && dateErr ? t('validation.dateOrder') : undefined}><Input type="date" value={v.dueDate} onChange={(e) => setV({ ...v, dueDate: e.target.value })} /></Field>
        <Field label={t('projects.priority')}><EnumSelect group="priority" codes={ProjectTaskPriorities} placeholder={false} value={v.priority} onChange={(e) => setV({ ...v, priority: e.target.value })} /></Field>
        <Field label={t('projects.skill')} hint={t('projectTasks.skillHint')}><Input value={v.skillCode} onChange={(e) => setV({ ...v, skillCode: e.target.value.toUpperCase() })} /></Field>
        <Field label={t('projectTasks.collaborators')} className="sm:col-span-2" error={serverErrors.collaboratorIdsCsv}>
          <CollaboratorsPicker members={team} value={collaborators} exclude={v.assigneeUserId} onChange={(ids) => { setCollaborators(ids); setServerErrors({ ...serverErrors, collaboratorIdsCsv: '' }); }} />
        </Field>
        <div className="flex flex-col gap-1.5 sm:col-span-2">
          <Checkbox label={t('projects.milestone')} checked={v.isMilestone} onChange={(e) => setV({ ...v, isMilestone: e.target.checked })} />
          <Checkbox label={t('projects.customerVisible')} checked={v.isCustomerVisible} onChange={(e) => setV({ ...v, isCustomerVisible: e.target.checked })} />
          <Checkbox label={t('projects.requiresApproval')} checked={v.requiresCustomerApproval} onChange={(e) => setV({ ...v, requiresCustomerApproval: e.target.checked })} />
        </div>
        {v.requiresCustomerApproval && (
          <Field label={t('projects.approvalType')} required error={touched && !v.approvalType ? t('validation.required') : undefined}>
            <EnumSelect group="approvalType" codes={ApprovalTypes} value={v.approvalType} onChange={(e) => setV({ ...v, approvalType: e.target.value })} />
          </Field>
        )}
        <Field label={t('common.description')} className="sm:col-span-2"><Textarea rows={3} value={v.description} onChange={(e) => setV({ ...v, description: e.target.value })} /></Field>
        <Field label={t('projects.internalNote')} className="sm:col-span-2"><Textarea rows={2} value={v.internalNote} onChange={(e) => setV({ ...v, internalNote: e.target.value })} /></Field>
        <div className="sm:col-span-2">
          <div className="mb-1.5 text-sm font-medium text-slate-700">{t('projectTasks.checklist')}</div>
          <ChecklistEditor items={checklist} onChange={(items) => { setChecklist(items); setServerErrors({ ...serverErrors, checklistJson: '' }); }}
            error={serverErrors.checklistJson || (touched && checklistErr ? t(checklistErr) : undefined)} />
        </div>
      </div>
      )}
    </Modal>
  );
}

export function ProgressDialog({ task, onClose, projectId, invalidate }: { task: ProjectTask | null; onClose: () => void; projectId: number; invalidate: Inv }) {
  const { t } = useTranslation();
  const [status, setStatus] = useState('TODO');
  const [pct, setPct] = useState(0);
  const [checklist, setChecklist] = useState<ChecklistItem[]>([]);
  useEffect(() => { if (task) { setStatus(task.status); setPct(task.progressPercent); setChecklist(parseChecklist(task.checklistJson)); } }, [task]);
  const hasChecklist = !!task && parseChecklist(task.checklistJson).length > 0;
  const save = useApiMutation({
    fn: () => api.post(`projects/${projectId}/tasks/${task!.id}/progress`, { status, progressPercent: pct, checklistJson: hasChecklist ? serializeChecklist(checklist) : null }),
    invalidate: [...invalidate, ['projects', projectId, 'tasks']], onSuccess: onClose,
  });
  return (
    <Modal open={!!task} onClose={onClose} size="sm" title={`${t('projects.updateProgress')} — ${task?.title ?? ''}`}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('common.status')}><EnumSelect group="projectTaskStatus" codes={ProjectTaskStatuses} placeholder={false} value={status} onChange={(e) => { setStatus(e.target.value); if (e.target.value === 'DONE') setPct(100); }} /></Field>
        <Field label={`${t('projects.progressPercent')}: ${pct}%`}><input type="range" min={0} max={100} step={5} value={pct} onChange={(e) => setPct(Number(e.target.value))} className="w-full accent-brand-700" /></Field>
        {hasChecklist && (
          <div>
            <div className="mb-1.5 text-sm font-medium text-slate-700">{t('projectTasks.checklist')}</div>
            <ChecklistEditor mode="toggle" items={checklist} onChange={setChecklist} />
          </div>
        )}
      </div>
    </Modal>
  );
}

export function DependencyDialog({ open, onClose, projectId, tasks, invalidate }: { open: boolean; onClose: () => void; projectId: number; tasks: ProjectTask[]; invalidate: Inv }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ predecessorId: '', successorId: '', type: 'FS', lagDays: '0' });
  useEffect(() => { if (open) setV({ predecessorId: '', successorId: '', type: 'FS', lagDays: '0' }); }, [open]);
  const save = useApiMutation({ fn: () => api.post(`projects/${projectId}/dependencies`, { predecessorId: Number(v.predecessorId), successorId: Number(v.successorId), type: v.type, lagDays: Number(v.lagDays) || 0 }), invalidate, onSuccess: onClose });
  const invalid = !v.predecessorId || !v.successorId || v.predecessorId === v.successorId;
  const opts = tasks.map((x) => <option key={x.id} value={x.id}>{x.wbsCode ? `${x.wbsCode} ` : ''}{x.title}</option>);
  return (
    <Modal open={open} onClose={onClose} title={t('projects.addDependency')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={invalid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Field label={t('projects.predecessor')} required className="sm:col-span-2"><Select value={v.predecessorId} onChange={(e) => setV({ ...v, predecessorId: e.target.value })}><option value="">{t('common.select')}</option>{opts}</Select></Field>
        <Field label={t('projects.successor')} required className="sm:col-span-2"><Select value={v.successorId} onChange={(e) => setV({ ...v, successorId: e.target.value })}><option value="">{t('common.select')}</option>{opts}</Select></Field>
        <Field label={t('projects.depType')}><EnumSelect group="dependencyType" codes={DependencyTypes} placeholder={false} value={v.type} onChange={(e) => setV({ ...v, type: e.target.value })} /></Field>
        <Field label={t('projects.lagDays')}><Input type="number" value={v.lagDays} onChange={(e) => setV({ ...v, lagDays: e.target.value })} /></Field>
      </div>
    </Modal>
  );
}

export function MemberDialog({ open, onClose, projectId, invalidate }: { open: boolean; onClose: () => void; projectId: number; invalidate: Inv }) {
  const { t } = useTranslation();
  const [v, setV] = useState({ userId: null as number | null, projectRole: 'CONSULTANT', allocationPercent: '100' });
  const [skill, setSkill] = useState('');
  const [skillQuery, setSkillQuery] = useState('');
  useEffect(() => { if (open) { setV({ userId: null, projectRole: 'CONSULTANT', allocationPercent: '100' }); setSkill(''); setSkillQuery(''); } }, [open]);
  const sugg = useApiQuery<StaffSuggestion[]>(['projects', 'suggestions', skillQuery], skillQuery ? 'projects/staff-suggestions' : null, { skillCode: skillQuery, minLevel: 1 });
  const save = useApiMutation({ fn: () => api.post(`projects/${projectId}/members`, { userId: v.userId, projectRole: v.projectRole, allocationPercent: Number(v.allocationPercent) || 100 }), invalidate, onSuccess: onClose });
  const alloc = Number(v.allocationPercent);
  const invalid = !v.userId || !(alloc > 0 && alloc <= 100);
  return (
    <Modal open={open} onClose={onClose} size="lg" title={t('projects.addMember')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={invalid} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label={t('projects.member')} required><UserSelect value={v.userId} onChange={(id) => setV({ ...v, userId: id })} /></Field>
        <Field label={t('projects.role')}><EnumSelect group="projectRole" codes={ProjectRoles} placeholder={false} value={v.projectRole} onChange={(e) => setV({ ...v, projectRole: e.target.value })} /></Field>
        <Field label={t('projects.allocation')} error={v.allocationPercent && !(alloc > 0 && alloc <= 100) ? t('validation.range', { min: 1, max: 100 }) : undefined}><Input type="number" min={1} max={100} value={v.allocationPercent} onChange={(e) => setV({ ...v, allocationPercent: e.target.value })} /></Field>
      </div>
      <div className="mt-4 rounded-lg border border-slate-200 p-3">
        <div className="mb-2 text-sm font-semibold text-slate-800">{t('projects.suggestions')}</div>
        <form className="mb-2 flex gap-2" onSubmit={(e) => { e.preventDefault(); setSkillQuery(skill.trim()); }}>
          <Input placeholder={t('projects.skill')} value={skill} onChange={(e) => setSkill(e.target.value.toUpperCase())} />
          <Button type="submit" variant="secondary" disabled={!skill.trim()}>{t('common.search')}</Button>
        </form>
        {skillQuery && <DataTable<StaffSuggestion> rows={sugg.data} loading={sugg.isLoading} error={sugg.error} rowKey={(s) => s.userId} onRowClick={(s) => setV({ ...v, userId: s.userId })}
          rowClassName={(s) => (s.userId === v.userId ? 'bg-brand-50' : undefined)} columns={[
            { key: 'fullName', header: t('projects.member') },
            { key: 'skillLevel', header: t('skills.level'), align: 'center' },
            { key: 'openTasks', header: t('projects.openTasks'), align: 'right' },
            { key: 'activeProjects', header: t('projects.activeProjects'), align: 'right' },
            { key: 'score', header: t('projects.score'), align: 'right' },
            { key: 'reason', header: t('projects.suggestReason'), render: (s) => <span className="text-xs text-slate-600">{s.reason}</span> },
          ]} />}
      </div>
    </Modal>
  );
}
