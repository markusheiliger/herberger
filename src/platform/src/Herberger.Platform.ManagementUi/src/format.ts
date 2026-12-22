const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

export function formatDateTime(value: string | null | undefined): string {
  return value === null || value === undefined ? '—' : dateTime.format(new Date(value));
}

const memberStatus: Record<string, string> = { invited: 'Invited', active: 'Active', revoked: 'Access revoked' };

export function memberStatusLabel(status: string): string {
  return memberStatus[status] ?? status;
}

const templates: Record<string, string> = {
  invitation: 'Invitation',
  recovery: 'Account recovery',
  'analysis-completed': 'Analysis completed',
  'analysis-failed': 'Analysis failed',
  'job-failed': 'Job failed',
  'manager-revoked': 'Staff Manager revoked',
};

export function templateLabel(template: string): string {
  return templates[template] ?? template;
}

const deliveryStatus: Record<string, string> = { queued: 'Queued', sent: 'Sent', failed: 'Failed' };

export function deliveryStatusLabel(status: string): string {
  return deliveryStatus[status] ?? status;
}

const reasons: Record<string, string> = {
  unauthenticated: 'Not signed in',
  revoked: 'Access revoked',
  forbidden: 'No permission',
  'out-of-scope': 'Outside the caller’s teams or job',
  expired: 'Credential expired',
};

export function denialReasonLabel(reason: string): string {
  return reasons[reason] ?? reason;
}

const callers: Record<string, string> = {
  anonymous: 'Anonymous',
  member: 'Member',
  manager: 'Staff Manager',
  job: 'Job',
};

export function callerKindLabel(kind: string): string {
  return callers[kind] ?? kind;
}

const inspectionState: Record<string, string> = {
  pending: 'Being inspected',
  accepted: 'Accepted',
  rejected: 'Rejected',
};

export function inspectionStateLabel(state: string): string {
  return inspectionState[state] ?? state;
}

const sizeUnits = ['bytes', 'KB', 'MB', 'GB', 'TB'];

/** Decimal units, as file managers show them. */
export function formatBytes(bytes: number): string {
  let value = bytes;
  let unit = 0;
  while (value >= 1000 && unit < sizeUnits.length - 1) {
    value /= 1000;
    unit++;
  }
  return unit === 0
    ? `${value} bytes`
    : `${value.toLocaleString(undefined, { maximumFractionDigits: 1 })} ${sizeUnits[unit]}`;
}

const managerStatus: Record<string, string> = {
  active: 'Active',
  revoked: 'Revoked',
};

export function managerStatusLabel(status: string): string {
  return managerStatus[status] ?? status;
}

const jobKinds: Record<string, string> = {
  detection: 'Detection',
  render: 'Rendering',
};

export function jobKindLabel(kind: string): string {
  return jobKinds[kind] ?? kind;
}

const attemptResults: Record<string, string> = {
  succeeded: 'Succeeded',
  failed: 'Failed',
  expired: 'Expired',
  withdrawn: 'Withdrawn',
};

/** A running attempt has no result yet. */
export function attemptResultLabel(result: string | null | undefined): string {
  return result === null || result === undefined ? 'Running' : (attemptResults[result] ?? result);
}

const stages: Record<string, string> = {
  waiting: 'Waiting for a Staff Manager',
  detecting: 'Detecting',
  rendering: 'Rendering',
  completed: 'Completed',
  failed: 'Failed',
  withdrawn: 'Withdrawn',
};

export function stageLabel(stage: string): string {
  return stages[stage] ?? stage;
}

const artifactKinds: Record<string, string> = {
  'detection-results': 'Detection results',
  'overlay-video': 'Overlay video',
};

export function artifactKindLabel(kind: string): string {
  return artifactKinds[kind] ?? kind;
}
