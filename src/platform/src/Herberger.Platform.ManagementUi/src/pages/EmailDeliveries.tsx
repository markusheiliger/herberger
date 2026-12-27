import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { api } from '../api/client';
import type { EmailDelivery } from '../api/types';
import { useBackgroundOperations, useOperationListDenial } from '../components/BackgroundOperations';
import { DataTable } from '../components/DataTable';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { deliveryStatusLabel, formatDateTime, templateLabel } from '../format';

/** Email delivery failures are shown here only (FR-038a). */
export function EmailDeliveries() {
  const filterId = useId();
  const [status, setStatus] = useState('failed');
  const onAccessDenied = useOperationListDenial('delivery');
  const list = usePagedList<EmailDelivery>(status === '' ? '/email-deliveries' : `/email-deliveries?status=${status}`, {
    announceFilterChanges: true,
    onAccessDenied,
  });
  const { reload } = list;
  const retry = useAction();
  const [busyId, setBusyId] = useState<string | null>(null);
  const filter = useRef<HTMLSelectElement>(null);
  // A list reload remounts rows, so any focused retry control that disappears hands focus to the filter.
  const retryButton = useCallback((button: HTMLButtonElement | null) => {
    return () => {
      if (button !== null && document.activeElement === button) filter.current?.focus();
    };
  }, []);
  const { operations, submit } = useBackgroundOperations();
  const retries = operations.filter((operation) => operation.kind === 'email');
  const retryStatuses = retries
    .filter(({ confirmBy, retryTarget, receiptMissing }) => confirmBy === undefined || (retryTarget && receiptMissing))
    .map(
      ({ id, retryId, status, targetUnavailable, receiptMissing }) =>
        `${id}:${retryId}:${status}:${targetUnavailable}:${receiptMissing}`,
    )
    .sort()
    .join(',');
  const previousStatuses = useRef(retryStatuses);

  useEffect(() => {
    if (previousStatuses.current !== retryStatuses) {
      previousStatuses.current = retryStatuses;
      reload();
    }
  }, [retryStatuses, reload]);

  const retryDelivery = async (delivery: EmailDelivery) => {
    setBusyId(delivery.id);
    await retry.run(async () => {
      const retryId =
        retries.find(({ id, receiptMissing }) => id === delivery.id && receiptMissing)?.retryId ?? crypto.randomUUID();
      const operation = {
        kind: 'email',
        id: delivery.id,
        label: delivery.recipient,
        status: 'queued',
        retryId,
      } as const;
      await submit(
        operation,
        () => api(`/email-deliveries/${delivery.id}/retry?operationId=${retryId}`, { method: 'POST' }),
        () => operation,
        { kind: 'delivery' },
      );
    });
    setBusyId(null);
  };

  return (
    <>
      <PageTitle title="Email deliveries" />
      <div className="field">
        <label htmlFor={filterId}>Show</label>
        <select ref={filter} id={filterId} value={status} onChange={(e) => setStatus(e.target.value)}>
          <option value="failed">Failed deliveries</option>
          <option value="queued">Queued deliveries</option>
          <option value="sent">Sent deliveries</option>
          <option value="">All deliveries</option>
        </select>
      </div>
      <DataTable
        caption="Email deliveries"
        preserveRowFocus
        list={list}
        rowKey={(d) => d.id}
        empty={
          status === 'failed'
            ? 'No email has failed. Nothing needs your attention.'
            : status === 'queued' || status === 'sent'
              ? `No ${status} email deliveries. Choose All deliveries under Show to view other statuses.`
              : 'There are no email deliveries yet. Inviting a member, requesting a password reset for an active account, or revoking a Staff Manager registration queues an email.'
        }
        columns={[
          { header: 'Recipient', cell: (d) => d.recipient },
          { header: 'Email', cell: (d) => templateLabel(d.template) },
          { header: 'Status', cell: (d) => deliveryStatusLabel(d.status) },
          { header: 'Attempts', cell: (d) => String(d.attemptCount) },
          { header: 'Last error', cell: (d) => d.lastError ?? '—' },
          { header: 'Created', cell: (d) => formatDateTime(d.createdAt) },
          {
            header: 'Actions',
            cell: (d) => {
              const action = retries.some(({ id, receiptMissing }) => id === d.id && receiptMissing)
                ? 'Retry submission'
                : 'Retry';
              return d.status === 'failed' &&
                ((retry.pending && busyId === d.id) ||
                  !retries.some(
                    ({ id, status, receiptMissing, targetUnavailable }) =>
                      id === d.id &&
                      (targetUnavailable || ((status === 'queued' || status === 'sent') && !receiptMissing)),
                  )) ? (
                <PendingButton
                  ref={retryButton}
                  type="button"
                  pending={retry.pending && busyId === d.id}
                  disabled={retry.pending && busyId !== d.id}
                  pendingLabel="Retrying…"
                  pendingAnnouncement={`Retrying email to ${d.recipient}.`}
                  nameSuffix={` email to ${d.recipient}`}
                  onClick={() => void retryDelivery(d)}
                >
                  {action}
                </PendingButton>
              ) : (
                '—'
              );
            },
          },
        ]}
      />
    </>
  );
}
