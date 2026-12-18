/** Project meetings & training sessions (api/v1/projects/{id}/meetings, portal, customer training history). Times are UTC ISO strings. */
export type MeetingType = 'MEETING' | 'TRAINING';
export type MeetingStatus = 'SCHEDULED' | 'DONE' | 'CANCELLED';
export const MeetingTypes: MeetingType[] = ['MEETING', 'TRAINING'];
export const MeetingStatuses: MeetingStatus[] = ['SCHEDULED', 'DONE', 'CANCELLED'];

export interface MeetingAttendee {
  meetingId: number; userId?: number | null; contactId?: number | null; fullName: string; email?: string | null; title?: string | null; attended?: boolean | null;
}

export interface ProjectMeeting {
  id: number; projectId: number; meetingType: MeetingType; title: string; agenda?: string | null; startAt: string; endAt: string;
  location?: string | null; onlineUrl?: string | null; status: MeetingStatus; isCustomerVisible: boolean; minutes?: string | null;
  minutesFileId?: number | null; minutesFileName?: string | null; completedAt?: string | null; completedByName?: string | null;
  cancelReason?: string | null; cancelledAt?: string | null; cancelledByName?: string | null; createdAt: string; createdByName?: string | null;
  rowVersion: string; staffAttendees: MeetingAttendee[]; customerAttendees: MeetingAttendee[];
}

export interface PortalMeeting {
  id: number; projectId: number; projectCode: string; projectName: string; meetingType: MeetingType; title: string; agenda?: string | null;
  startAt: string; endAt: string; location?: string | null; onlineUrl?: string | null; status: MeetingStatus; minutes?: string | null;
  minutesFileId?: number | null; minutesFileName?: string | null; staffAttendees: string[]; customerAttendees: string[];
}

export interface CustomerTraining {
  id: number; projectId: number; projectCode: string; projectName: string; title: string; startAt: string; endAt: string; location?: string | null;
  minutes?: string | null; minutesFileId?: number | null; minutesFileName?: string | null; completedAt?: string | null;
  trainers: MeetingAttendee[]; trainees: MeetingAttendee[];
}

export interface MeetingInput {
  meetingType: MeetingType; title: string; agenda: string | null; startAt: string | null; endAt: string | null; location: string | null;
  onlineUrl: string | null; isCustomerVisible: boolean; staffUserIds: number[]; contactIds: number[]; rowVersion?: string | null;
}
