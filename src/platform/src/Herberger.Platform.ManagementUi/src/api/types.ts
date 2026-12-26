export interface Me {
  id: string;
  email: string;
  displayName: string;
  isAdministrator: boolean;
  notificationEmailsEnabled: boolean;
}

export type MemberStatus = 'invited' | 'active' | 'revoked';

export interface Member {
  id: string;
  email: string;
  displayName: string;
  isAdministrator: boolean;
  status: MemberStatus | string;
  invitedAt: string;
  activatedAt?: string | null;
  revokedAt?: string | null;
  version: number;
}

export interface Team {
  id: string;
  name: string;
  archived: boolean;
  archivedAt?: string | null;
  createdAt: string;
  version: number;
  coachAssignmentVersion: number;
}

export interface TeamCoach {
  memberId: string;
  displayName: string;
  assignedAt: string;
}

export interface EmailDelivery {
  id: string;
  template: string;
  recipient: string;
  status: 'queued' | 'sent' | 'failed' | string;
  attemptCount: number;
  lastError?: string | null;
  createdAt: string;
  sentAt?: string | null;
}

export interface AccessDenial {
  id: string;
  occurredAt: string;
  callerKind: string;
  callerId?: string | null;
  operation: string;
  reason: string;
}

export interface MediaDeletion {
  id: string;
  status: 'pending' | 'retrying' | 'completed';
  totalObjects: number;
  remainingObjects: number;
  discovering: boolean;
}

export interface ManagedVideo {
  id: string;
  matchId: string;
  matchTitle: string;
  teamName: string;
  originalFileName: string;
  inspectionState: string;
  sizeBytes: number;
  createdAt: string;
  version: number;
}

export interface StaffManager {
  id: string;
  displayName: string;
  contactEmail: string;
  status: string;
  registeredAt: string;
  revokedAt?: string | null;
  lastSeenAt?: string | null;
  settlementStatus?: 'pending' | 'retrying' | 'completed';
}

export interface StaffManagerRegistered {
  id: string;
  displayName: string;
  contactEmail: string;
  status: string;
  registeredAt: string;
  secret: string;
}

export interface ManagerAttempt {
  id: string;
  jobId: string;
  jobKind: string;
  attemptNumber: number;
  claimedAt: string;
  lastProgressAt?: string | null;
  progressPercent?: number | null;
  endedAt?: string | null;
  result?: string | null;
  failureReason?: string | null;
}

export interface ManagedArtifact {
  id: string;
  kind: string;
  sizeBytes: number;
  createdAt: string;
  version: number;
}

export interface ManagedAnalysis {
  id: string;
  videoId: string;
  videoFileName: string;
  matchId: string;
  matchTitle: string;
  teamName: string;
  requestedByName: string;
  stage: string;
  stageChangedAt: string;
  failureReason?: string;
  createdAt: string;
  artifacts: ManagedArtifact[];
}
