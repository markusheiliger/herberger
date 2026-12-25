import { useEffect, useId, useRef, useState } from 'react';
import { api } from '../api/client';
import type { EmailDelivery } from '../api/types';
import { useBackgroundOperations } from '../components/BackgroundOperations';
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
  const list = usePagedList<EmailDelivery>(status === '' ? '/email-deliveries' : `/email-deliveries?status=${status}`);
  const { reload } = list;
  const retry = useAction();
  const [busyId, setBusyId] = useState<string | null>(null);
  const { operations, track } = useBackgroundOperations();
  const retries = operations.filter((operation) => operation.kind === 'email');
  const retryStatuses = retries
    .map(({ id, status }) => `${id}:${status}`)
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
      await api(`/email-deliveries/${delivery.id}/retry`, { method: 'POST' });
      track({ kind: 'email', id: delivery.id, label: delivery.recipient, status: 'queued' });
      return `The email to ${delivery.recipient} is queued again.`;
    });
    setBusyId(null);
  };

  return (
    <>
      <PageTitle title="Email deliveries" />
      <div className="field">
        <label htmlFor={filterId}>Show</label>
        <select id={filterId} value={status} onChange={(e) => setStatus(e.target.value)}>
          <option value="failed">Failed deliveries</option>
          <option value="queued">Queued deliveries</option>
          <option value="sent">Sent deliveries</option>
          <option value="">All deliveries</option>
        </select>
      </div>
      <DataTable
        caption="Email deliveries"
        list={list}
        rowKey={(d) => d.id}
        empty={
          status === 'failed'
            ? 'No email has failed. Nothing needs your attention.'
            : 'There are no email deliveries to show.'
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
            cell: (d) =>
              d.status === 'failed' && !retries.some(({ id, status }) => id === d.id && status === 'queued') ? (
                <PendingButton
                  type="button"
                  pending={retry.pending && busyId === d.id}
                  disabled={retry.pending && busyId !== d.id}
                  pendingLabel="Retrying…"
                  aria-label={`Retry email to ${d.recipient}`}
                  onClick={() => void retryDelivery(d)}
                >
                  Retry
                </PendingButton>
              ) : (
                '—'
              ),
          },
        ]}
      />
    </>
  );
}
