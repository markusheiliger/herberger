import { useId, useState } from 'react';
import { api } from '../api/client';
import type { EmailDelivery } from '../api/types';
import { DataTable } from '../components/DataTable';
import { useNotify } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { usePollStatus } from '../components/usePollStatus';
import { deliveryStatusLabel, formatDateTime, templateLabel } from '../format';

function RetryProgress({ delivery, update }: { delivery: EmailDelivery; update: (delivery: EmailDelivery) => void }) {
  const notify = useNotify();
  const confirmed = usePollStatus<EmailDelivery>(`/email-deliveries/${delivery.id}`, (current) => {
    update(current);
    if (current.status === 'queued') return false;
    if (current.status === 'sent') {
      notify('success', `The email to ${current.recipient} was sent.`);
    } else {
      notify('error', `The email to ${current.recipient} failed again. Check the last error before retrying.`);
    }
    return true;
  });

  return (
    <p aria-live="polite">
      {confirmed
        ? `The email to ${delivery.recipient} is queued for another attempt.`
        : `The retry status for ${delivery.recipient} could not be confirmed yet.`}
    </p>
  );
}

/** Email delivery failures are shown here only (FR-038a). */
export function EmailDeliveries() {
  const filterId = useId();
  const [status, setStatus] = useState('failed');
  const list = usePagedList<EmailDelivery>(status === '' ? '/email-deliveries' : `/email-deliveries?status=${status}`);
  const retry = useAction();
  const [busyId, setBusyId] = useState<string | null>(null);
  const [tracking, setTracking] = useState<EmailDelivery[]>([]);

  const retryDelivery = async (delivery: EmailDelivery) => {
    setBusyId(delivery.id);
    await retry.run(async () => {
      await api(`/email-deliveries/${delivery.id}/retry`, { method: 'POST' });
      setTracking((pending) => [...pending, delivery]);
      list.reload();
      return undefined;
    });
    setBusyId(null);
  };

  const updateRetry = (delivery: EmailDelivery) => {
    if (delivery.status === 'queued') {
      list.replace(delivery, (item) => item.id);
      return;
    }
    setTracking((pending) => pending.filter((item) => item.id !== delivery.id));
    list.reload();
  };

  return (
    <>
      <PageTitle title="Email deliveries" />
      {tracking.map((delivery) => (
        <RetryProgress key={delivery.id} delivery={delivery} update={updateRetry} />
      ))}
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
              d.status === 'failed' && !tracking.some((delivery) => delivery.id === d.id) ? (
                <PendingButton
                  type="button"
                  pending={retry.pending && busyId === d.id}
                  pendingLabel="Retrying…"
                  disabled={retry.pending && busyId !== d.id}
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
