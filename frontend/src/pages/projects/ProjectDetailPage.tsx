import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Flag, GitMerge, History, Lock, Pencil, Plus, Trash2, TrendingUp, UserMinus } from 'lucide-react';
import clsx from 'clsx';
import { useParams, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { ProjectStatuses } from '@/lib/codes';
import { formatDate, formatDateTime, formatMoney } from '@/lib/format';
import { useApiMutation } from '@/lib/hooks';
import { useEnumLabel } from '@/lib/i18n-helpers';
import { P } from '@/lib/permissions';
import type { GanttData, ProjectDetail, ProjectMember, ProjectTask } from '@/types/delivery';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { DataTable } from '@/components/ui/DataTable';
import { EnumSelect, Field, Textarea } from '@/components/ui/form';
import { ConfirmDialog, Modal } from '@/components/ui/Modal';
import { Badge, StatusBadge } from '@/components/ui/Badge';
import { Tabs } from '@/components/ui/Tabs';
import { ErrorState, LoadingState } from '@/components/ui/states';
import { GanttChart } from '@/components/delivery/GanttChart';
import { ProjectDiscussion, TaskCommentsButton, TaskCommentsDrawer } from '@/components/delivery/ProjectDiscussion';
import { ApprovalsPanel } from '@/components/delivery/ApprovalsPanel';
import { DataSubmissionsPanel } from '@/components/delivery/DataSubmissionsPanel';
import { ProjectDocumentsPanel } from '@/components/delivery/ProjectDocumentsPanel';
import { ProjectMeetingsPanel } from '@/components/delivery/ProjectMeetingsPanel';
import { ProjectCostsPanel } from './ProjectCostsPanel';
import { ProjectFormDialog } from './ProjectFormDialog';
import { ProgressBar } from './ProjectsPage';
import { DependencyDialog, MemberDialog, orderTasks, ProgressDialog, TaskDialog } from './ProjectTaskDialogs';
import { TaskHistoryDialog } from './ProjectTaskExtras';
import { AskAiButton } from '@/components/ai/AskAiButton';

function StatusDialog({ open, onClose, projectId, current }: { open: boolean; onClose: () => void; projectId: number; current: string }) {
  const { t } = useTranslation();
  const [status, setStatus] = useState(current);
  const [note, setNote] = useState('');
  const save = useApiMutation({ fn: () => api.post(`projects/${projectId}/status`, { status, note: note || null }), invalidate: [['projects']], onSuccess: onClose });
  return (
    <Modal open={open} onClose={onClose} size="sm" title={t('projects.changeStatus')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={status === current} loading={save.isPending} onClick={() => save.mutate()}>{t('common.save')}</Button></>}>
      <div className="space-y-3">
        <Field label={t('common.status')}><EnumSelect group="projectStatus" codes={ProjectStatuses} placeholder={false} value={status} onChange={(e) => setStatus(e.target.value)} /></Field>
        <Field label={t('common.note')}><Textarea value={note} onChange={(e) => setNote(e.target.value)} /></Field>
      </div>
    </Modal>
  );
}

export function ProjectGanttTab({ path }: { path: string }) {
  const q = useQuery({ queryKey: ['projects', path, 'gantt'], queryFn: () => api.get<GanttData>(path) });
  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  return <GanttChart data={q.data} />;
}

const PROJECT_TABS = ['overview', 'tasks', 'gantt', 'members', 'approvals', 'data', 'meetings', 'comments', 'files'] as const;

export default function ProjectDetailPage() {
  const { id: idParam } = useParams();
  const id = Number(idParam);
  const { t } = useTranslation();
  const { can } = useAuth();
  const label = useEnumLabel();
  const qc = useQueryClient();
  const [sp] = useSearchParams();
  // notifications link to a tab (e.g. ?tab=gantt after a holiday falls inside open tasks)
  const [tab, setTab] = useState(() => (PROJECT_TABS as readonly string[]).includes(sp.get('tab') ?? '') ? sp.get('tab')! : sp.get('task') ? 'tasks' : 'overview');
  const focusTask = Number(sp.get('task')) || null; // task notifications (assigned / overdue) link here
  const [historyTask, setHistoryTask] = useState<ProjectTask | null>(null);
  const q = useQuery({ queryKey: ['projects', id], queryFn: () => api.get<ProjectDetail>(`projects/${id}`) });
  const [editing, setEditing] = useState(false);
  const [statusOpen, setStatusOpen] = useState(false);
  const [baselineOpen, setBaselineOpen] = useState(false);
  const [taskEdit, setTaskEdit] = useState<ProjectTask | null | 'new'>(null);
  const [progressTask, setProgressTask] = useState<ProjectTask | null>(null);
  const [deleteTask, setDeleteTask] = useState<ProjectTask | null>(null);
  const [depOpen, setDepOpen] = useState(false);
  const [memberOpen, setMemberOpen] = useState(false);
  const [removeMember, setRemoveMember] = useState<ProjectMember | null>(null);
  const [discussTask, setDiscussTask] = useState<ProjectTask | null>(null);
  const inv = [['projects']];
  const baseline = useApiMutation({ fn: () => api.post(`projects/${id}/baseline`), invalidate: inv, onSuccess: () => setBaselineOpen(false) });
  const delTask = useApiMutation({ fn: (taskId: number) => api.del(`projects/${id}/tasks/${taskId}`), invalidate: inv, success: t('common.deleted'), onSuccess: () => setDeleteTask(null) });
  const delMember = useApiMutation({ fn: (userId: number) => api.del(`projects/${id}/members/${userId}`), invalidate: inv, onSuccess: () => setRemoveMember(null) });

  if (q.isLoading) return <LoadingState />;
  if (q.error || !q.data) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  const { project: p, phases, members, tasks, approvals } = q.data;
  const manage = can(P.ProjectsManage);
  const updateTasks = can({ anyOf: [P.ProjectsManage, P.ProjectsTasksUpdate] });
  const taskTitle = (tid: number) => tasks.find((x) => x.id === tid)?.title;
  const pending = approvals.filter((a) => a.status === 'PENDING').length;

  return (
    <div>
      <PageHeader backTo="/projects" title={<span className="flex flex-wrap items-center gap-2">{p.name}<StatusBadge group="projectStatus" code={p.status} /><StatusBadge group="health" code={p.healthStatus} /></span>}
        subtitle={<span className="font-mono">{p.code} · {p.customerName}</span>}
        actions={
          <>
            <AskAiButton entityType="PROJECT" id={p.id} label={p.code} />
            {manage && <Button variant="secondary" icon={<Pencil className="h-4 w-4" />} onClick={() => setEditing(true)}>{t('common.edit')}</Button>}
            {manage && <Button variant="secondary" icon={<Flag className="h-4 w-4" />} onClick={() => setBaselineOpen(true)}>{t('projects.setBaseline')}</Button>}
            {manage && <Button onClick={() => setStatusOpen(true)}>{t('projects.changeStatus')}</Button>}
          </>
        } />
      <Tabs active={tab} onChange={setTab} tabs={[
        { key: 'overview', label: t('projects.tabOverview') },
        { key: 'tasks', label: t('projects.tabTasks'), count: tasks.length },
        { key: 'gantt', label: t('projects.tabGantt') },
        { key: 'members', label: t('projects.tabMembers'), count: members.length },
        { key: 'approvals', label: t('projects.tabApprovals'), count: pending || undefined },
        { key: 'data', label: t('projects.tabData') },
        { key: 'meetings', label: t('projectMeetings.tab') },
        { key: 'comments', label: t('projects.tabComments') },
        { key: 'files', label: t('projectDocuments.tab') },
        { key: 'costs', label: t('reportsX.costs.tab'), hidden: !can(P.ProjectsCostsView) },
      ]} />
      <div className="mt-4">
        {tab === 'overview' && (
          <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
            <Card title={t('projects.tabOverview')} className="xl:col-span-2">
              <InfoGrid items={[
                { label: t('projects.progress'), value: <ProgressBar value={p.progressPercent} /> },
                { label: t('projects.pm'), value: p.projectManagerName },
                { label: t('projects.contract'), value: p.contractCode },
                { label: t('projects.product'), value: p.productName ?? label('productLine', p.productLine) },
                { label: t('projects.startDate'), value: formatDate(p.startDate) },
                { label: t('projects.plannedEndDate'), value: formatDate(p.plannedEndDate) },
                { label: t('projects.actualEndDate'), value: formatDate(p.actualEndDate) },
                { label: t('projects.baselineSetAt'), value: formatDateTime(p.baselineSetAt) },
                { label: t('projects.budget'), value: p.budget != null ? formatMoney(p.budget) : '—' },
                { label: t('projects.warrantyEnd'), value: formatDate(p.warrantyEndDate) },
                { label: t('projects.maintenanceEnd'), value: formatDate(p.maintenanceEndDate) },
                { label: t('projects.overdueTasks'), value: tasks.filter((x) => x.isOverdue).length },
                { label: t('projects.scope'), value: <span className="whitespace-pre-wrap">{p.scope ?? '—'}</span>, full: true },
                { label: t('projects.customerSummary'), value: <span className="whitespace-pre-wrap">{p.customerSummary ?? '—'}</span>, full: true },
              ]} />
            </Card>
            <Card title={t('projects.phases')} bodyClassName="p-0">
              <ul className="divide-y divide-slate-100">
                {phases.map((ph) => (
                  <li key={ph.id} className="px-4 py-2.5">
                    <div className="flex items-center justify-between text-sm"><span className="font-medium">{ph.name}</span><span className="text-xs text-slate-500">{ph.doneCount}/{ph.taskCount}</span></div>
                    <div className="mt-1 flex items-center justify-between gap-2">
                      <ProgressBar value={ph.taskCount ? (ph.doneCount / ph.taskCount) * 100 : 0} tone="accent" />
                      <span className="text-xs text-slate-500">{formatDate(ph.startDate)} → {formatDate(ph.dueDate)}</span>
                    </div>
                  </li>
                ))}
              </ul>
            </Card>
          </div>
        )}
        {tab === 'tasks' && (
          <Card title={t('projects.tabTasks')} bodyClassName="p-0" actions={manage && (
            <>
              <Button size="sm" variant="secondary" icon={<GitMerge className="h-4 w-4" />} onClick={() => setDepOpen(true)}>{t('projects.addDependency')}</Button>
              <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setTaskEdit('new')}>{t('projects.addTask')}</Button>
            </>
          )}>
            <DataTable<{ task: ProjectTask; depth: number }> rows={orderTasks(tasks)} rowKey={(r) => r.task.id}
              rowClassName={(r) => (r.task.id === focusTask ? 'bg-amber-50' : r.task.isOverdue ? 'bg-red-50/40' : undefined)} columns={[
                { key: 'wbs', header: t('projects.wbs'), render: (r) => <span className="font-mono text-xs">{r.task.wbsCode}</span> },
                { key: 'title', header: t('projects.taskTitle'), render: (r) => (
                  <div style={{ paddingLeft: r.depth * 16 }} className="flex items-center gap-1.5">
                    {r.task.isMilestone && <span className="inline-block h-2.5 w-2.5 rotate-45 bg-brand-700" title={t('projects.milestone')} />}
                    <span className={clsx(r.depth === 0 && 'font-medium')}>{r.task.title}</span>
                    {!r.task.isCustomerVisible && <Lock className="h-3 w-3 text-slate-400" aria-label={t('projects.internalBadge')} />}
                  </div>
                ) },
                { key: 'phase', header: t('projects.phase'), render: (r) => <span className="text-xs">{phases.find((x) => x.id === r.task.phaseId)?.name ?? r.task.phaseCode ?? '—'}</span> },
                { key: 'assignee', header: t('projects.assignee'), render: (r) => r.task.assigneeName ?? <span className="text-slate-400">{t('common.unassigned')}</span> },
                { key: 'dates', header: t('projects.due'), render: (r) => (
                  <div className="text-xs">
                    <div>{formatDate(r.task.startDate)} → <span className={clsx(r.task.isOverdue && 'font-semibold text-red-600')}>{formatDate(r.task.dueDate)}</span></div>
                    {r.task.baselineDueDate && r.task.baselineDueDate !== r.task.dueDate && <div className="text-slate-400">{t('projects.baselineDue')}: {formatDate(r.task.baselineDueDate)}</div>}
                  </div>
                ) },
                { key: 'status', header: t('common.status'), render: (r) => (
                  <div className="flex flex-wrap gap-1">
                    <StatusBadge group="projectTaskStatus" code={r.task.status} />
                    {r.task.isOverdue && <Badge tone="danger">{t('projects.overdue')}</Badge>}
                    {r.task.requiresCustomerApproval && <Badge tone="info">{label('approvalType', r.task.approvalType)}</Badge>}
                  </div>
                ) },
                { key: 'progress', header: t('projects.progress'), render: (r) => <ProgressBar value={r.task.progressPercent} /> },
                { key: 'actions', header: '', align: 'right', render: (r) => (
                  <div className="flex justify-end gap-1">
                    <TaskCommentsButton onClick={() => setDiscussTask(r.task)} />
                    <Button size="sm" variant="ghost" icon={<History className="h-4 w-4" />} title={t('projectTasks.history')} aria-label={t('projectTasks.history')} onClick={() => setHistoryTask(r.task)} />
                    {updateTasks && <Button size="sm" variant="ghost" icon={<TrendingUp className="h-4 w-4" />} title={t('projects.updateProgress')} onClick={() => setProgressTask(r.task)} />}
                    {manage && <Button size="sm" variant="ghost" icon={<Pencil className="h-4 w-4" />} title={t('common.edit')} onClick={() => setTaskEdit(r.task)} />}
                    {manage && <Button size="sm" variant="ghost" icon={<Trash2 className="h-4 w-4 text-red-500" />} title={t('common.delete')} onClick={() => setDeleteTask(r.task)} />}
                  </div>
                ) },
              ]} />
          </Card>
        )}
        {tab === 'gantt' && <Card><ProjectGanttTab path={`projects/${id}/gantt`} /></Card>}
        {tab === 'members' && (
          <Card title={t('projects.tabMembers')} bodyClassName="p-0" actions={manage && <Button size="sm" icon={<Plus className="h-4 w-4" />} onClick={() => setMemberOpen(true)}>{t('projects.addMember')}</Button>}>
            <DataTable<ProjectMember> rows={members} rowKey={(m) => m.userId} columns={[
              { key: 'fullName', header: t('projects.member'), render: (m) => <div><div className="font-medium">{m.fullName}</div><div className="text-xs text-slate-500">{m.email}</div></div> },
              { key: 'title', header: t('users.title2') },
              { key: 'projectRole', header: t('projects.role'), render: (m) => label('projectRole', m.projectRole) },
              { key: 'allocationPercent', header: t('projects.allocation'), align: 'right', render: (m) => `${m.allocationPercent}%` },
              { key: 'x', header: '', align: 'right', render: (m) => manage && m.projectRole !== 'PM' && <Button size="sm" variant="ghost" icon={<UserMinus className="h-4 w-4 text-red-500" />} title={t('projects.removeMember')} onClick={() => setRemoveMember(m)} /> },
            ]} />
          </Card>
        )}
        {tab === 'approvals' && <Card><ApprovalsPanel approvals={approvals} mode="staff" projectId={id} tasks={tasks} canManage={manage} invalidate={inv} /></Card>}
        {tab === 'data' && <Card><DataSubmissionsPanel projectId={id} basePath={`projects/${id}`} canUpload={updateTasks} canReview={updateTasks} /></Card>}
        {tab === 'comments' && <Card><ProjectDiscussion base={`projects/${id}`} queryKey={['projects', id]} allowInternal taskTitle={taskTitle} /></Card>}
        {tab === 'files' && <ProjectDocumentsPanel projectId={id} phases={phases} projectManagerId={p.projectManagerId} />}
        {tab === 'costs' && can(P.ProjectsCostsView) && <ProjectCostsPanel projectId={id} />}
        {tab === 'meetings' && <ProjectMeetingsPanel projectId={id} customerId={p.customerId} projectManagerId={p.projectManagerId} members={members} />}
      </div>
      <ProjectFormDialog open={editing} onClose={() => setEditing(false)} project={p} />
      <StatusDialog open={statusOpen} onClose={() => setStatusOpen(false)} projectId={id} current={p.status} />
      <ConfirmDialog open={baselineOpen} onClose={() => setBaselineOpen(false)} message={t('projects.baselineConfirm')} loading={baseline.isPending} onConfirm={() => baseline.mutate()} />
      <TaskDialog open={taskEdit !== null} onClose={() => setTaskEdit(null)} projectId={id} task={taskEdit === 'new' ? null : taskEdit} phases={phases} tasks={tasks} invalidate={inv} members={members} />
      <TaskHistoryDialog projectId={id} task={historyTask} onClose={() => setHistoryTask(null)} />
      <ProgressDialog task={progressTask} onClose={() => setProgressTask(null)} projectId={id} invalidate={inv} />
      <DependencyDialog open={depOpen} onClose={() => { setDepOpen(false); void qc.invalidateQueries({ queryKey: ['projects', `projects/${id}/gantt`] }); }} projectId={id} tasks={tasks} invalidate={inv} />
      <MemberDialog open={memberOpen} onClose={() => setMemberOpen(false)} projectId={id} invalidate={inv} />
      <TaskCommentsDrawer task={discussTask} onClose={() => setDiscussTask(null)} base={`projects/${id}`} queryKey={['projects', id]} allowInternal />
      <ConfirmDialog open={!!deleteTask} onClose={() => setDeleteTask(null)} danger loading={delTask.isPending} onConfirm={() => deleteTask && delTask.mutate(deleteTask.id)} />
      <ConfirmDialog open={!!removeMember} onClose={() => setRemoveMember(null)} danger message={t('projects.confirmRemove')} loading={delMember.isPending} onConfirm={() => removeMember && delMember.mutate(removeMember.userId)} />
    </div>
  );
}
