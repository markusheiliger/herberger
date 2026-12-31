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
  coachIds: string[];
  version: number;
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
  settlementStatus: string | null;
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
  attemptId: string;
  jobId: string;
  kind: string;
  attemptNumber: number;
  claimedAt: string;
  lastProgressAt?: string | null;
  progressPercent?: number | null;
  endedAt?: string | null;
  result?: string | null;
  failureReason?: string | null;
  traceId: string;
  hasLog: boolean;
}

export interface AttemptHistory {
  traceId: string;
  progress: { count: number; firstAt?: string; lastAt?: string; lastPercent?: number };
  events: {
    kind: string;
    occurredAt: string;
    detail: { kind?: string; sizeBytes?: number; result?: string; failureReason?: string } | null;
  }[];
  rejections: { errorType: string; count: number; firstAt: string; lastAt: string }[];
  nextCursor: string | null;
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
