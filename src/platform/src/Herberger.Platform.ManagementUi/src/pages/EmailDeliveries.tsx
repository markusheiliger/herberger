import { useCallback, useEffect, useId, useState } from 'react';
import { api, type Page } from '../api/client';
import type { EmailDelivery } from '../api/types';
import { DataTable } from '../components/DataTable';
import { useNotify } from '../components/Notices';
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
  const notify = useNotify();
  const [busyId, setBusyId] = useState<string | null>(null);
  const [tracking, setTracking] = useState<EmailDelivery[]>([]);

  const finishTracking = useCallback(
    (id: string) => {
      setTracking((current) => current.filter((delivery) => delivery.id !== id));
      reload();
    },
    [reload],
  );

  const retryDelivery = async (delivery: EmailDelivery) => {
    setBusyId(delivery.id);
    await retry.run(async () => {
      await api(`/email-deliveries/${delivery.id}/retry`, { method: 'POST' });
      setTracking((current) => [...current, delivery]);
      reload();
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
      {tracking.map((delivery) => (
        <DeliveryRetryStatus key={delivery.id} delivery={delivery} finish={finishTracking} notify={notify} />
      ))}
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

function DeliveryRetryStatus({
  delivery,
  finish,
  notify,
}: {
  delivery: EmailDelivery;
  finish: (id: string) => void;
  notify: ReturnType<typeof useNotify>;
}) {
  const { id, recipient } = delivery;
  useEffect(() => {
    let stopped = false;
    let statusUnavailable = false;
    let timer: ReturnType<typeof setTimeout>;
    const check = async () => {
      try {
        const { data } = await api<Page<EmailDelivery>>(`/email-deliveries?deliveryId=${id}&limit=1`);
        if (stopped) return;
        const latest = data.items[0];
        if (latest === undefined) {
          notify('error', `The email to ${recipient} is no longer listed. Check the delivery list.`);
          finish(id);
          return;
        }
        statusUnavailable = false;
        if (latest.status !== 'queued') {
          if (latest.status === 'sent') {
            notify('success', `The email to ${recipient} was sent.`);
          } else {
            notify('error', `The email to ${recipient} failed again. Check the last error before retrying.`);
          }
          finish(id);
          return;
        }
      } catch {
        if (stopped) return;
        if (!statusUnavailable) {
          notify('error', `Couldn’t check delivery to ${recipient}. The status will be checked again automatically.`);
          statusUnavailable = true;
        }
      }
      timer = setTimeout(() => void check(), 1000);
    };
    timer = setTimeout(() => void check(), 1000);
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [id, recipient, finish, notify]);
  return null;
}
