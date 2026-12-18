import { useMemo } from 'react';
import { ArrowRight, CalendarClock, Download, GraduationCap, Users } from 'lucide-react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { useApiQuery } from '@/lib/hooks';
import { splitMeetings } from '@/lib/meetings';
import { useToast } from '@/lib/toast';
import type { PortalMeeting } from '@/types/meetings';
import { Card } from '@/components/ui/Card';
import { EmptyState, ErrorState, LoadingState } from '@/components/ui/states';
import { MeetingStatusBadge, MeetingTypeBadge, MeetingWhen, MeetingWhere } from './ProjectMeetingsPanel';

function PortalMeetingItem({ m, showProject }: { m: PortalMeeting; showProject?: boolean }) {
  const { t } = useTranslation();
  const toast = useToast();
  return (
    <li className="flex gap-3 px-4 py-3" data-testid={`portal-meeting-${m.id}`}>
      <MeetingWhen startAt={m.startAt} endAt={m.endAt} />
      <div className="min-w-0 flex-1 space-y-1">
        <div className="flex flex-wrap items-center gap-2">
          {m.meetingType === 'TRAINING' ? <GraduationCap className="h-4 w-4 text-brand-700" /> : <CalendarClock className="h-4 w-4 text-slate-500" />}
          <span className="font-medium text-slate-900">{m.title}</span>
          <MeetingTypeBadge type={m.meetingType} />
          {!showProject && <MeetingStatusBadge status={m.status} />}
        </div>
        {showProject && (
          <Link to={`/portal/projects/${m.projectId}?tab=meetings`} className="inline-flex items-center gap-1 text-xs text-slate-500 hover:text-brand-700">
            {m.projectCode} · {m.projectName}<ArrowRight className="h-3 w-3" />
          </Link>
        )}
        <MeetingWhere location={m.location} onlineUrl={m.status === 'SCHEDULED' ? m.onlineUrl : null} />
        {!showProject && m.agenda && <p className="whitespace-pre-wrap text-sm text-slate-600">{m.agenda}</p>}
        {(m.staffAttendees.length > 0 || m.customerAttendees.length > 0) && (
          <p className="flex items-center gap-1 text-xs text-slate-500"><Users className="h-3.5 w-3.5" />{[...m.staffAttendees, ...m.customerAttendees].join(', ')}</p>
        )}
        {m.status === 'DONE' && m.minutes && (
          <details className="rounded-md bg-emerald-50/60 p-2 text-sm">
            <summary className="cursor-pointer text-xs font-medium text-emerald-800">{t(m.meetingType === 'TRAINING' ? 'projectMeetings.trainingContent' : 'projectMeetings.minutes')}</summary>
            <p className="mt-1 whitespace-pre-wrap text-slate-700">{m.minutes}</p>
            {m.minutesFileId && (
              <button type="button" className="mt-1 inline-flex items-center gap-1 text-xs text-brand-700 hover:underline"
                onClick={() => void api.download(`files/${m.minutesFileId}/download`, m.minutesFileName ?? 'minutes').catch((e) => toast.error(errorMessage(e)))}>
                <Download className="h-3.5 w-3.5" />{m.minutesFileName}
              </button>
            )}
          </details>
        )}
      </div>
    </li>
  );
}

/** "Lịch họp & đào tạo" tab of the portal project page: customer-visible schedule and minutes of the project. */
export function PortalProjectMeetings({ projectId }: { projectId: number }) {
  const { t } = useTranslation();
  const q = useApiQuery<PortalMeeting[]>(['portal', 'projects', projectId, 'meetings'], `portal/projects/${projectId}/meetings`);
  const groups = useMemo(() => splitMeetings(q.data ?? []), [q.data]);
  if (q.isLoading) return <LoadingState />;
  if (q.error) return <ErrorState error={q.error} onRetry={() => void q.refetch()} />;
  if (!q.data?.length) return <Card><EmptyState message={t('projectMeetings.empty')} /></Card>;
  return (
    <div className="space-y-4" data-testid="portal-project-meetings">
      {([['upcoming', groups.upcoming], ['past', groups.past]] as const).map(([key, rows]) => rows.length > 0 && (
        <Card key={key} title={t(`projectMeetings.${key}`)} bodyClassName="p-0">
          <ul className="divide-y divide-slate-100">{rows.map((m) => <PortalMeetingItem key={m.id} m={m} />)}</ul>
        </Card>
      ))}
    </div>
  );
}

/** Portal home page card: upcoming meetings and training sessions across the company's projects. */
export function PortalUpcomingMeetingsCard({ className }: { className?: string }) {
  const { t } = useTranslation();
  const q = useApiQuery<PortalMeeting[]>(['portal', 'meetings', 'upcoming'], 'portal/meetings/upcoming');
  return (
    <Card title={t('projectMeetings.upcomingCard')} bodyClassName="p-0" className={className}>
      <div data-testid="portal-upcoming-meetings">
        {q.isLoading ? <LoadingState /> : q.error ? <ErrorState error={q.error} onRetry={() => void q.refetch()} />
          : !q.data?.length ? <EmptyState message={t('projectMeetings.noUpcoming')} />
          : <ul className="divide-y divide-slate-100">{q.data.map((m) => <PortalMeetingItem key={m.id} m={m} showProject />)}</ul>}
      </div>
    </Card>
  );
}
