import { useId, useState } from 'react';
import { api } from '../api/client';
import type { EmailDelivery } from '../api/types';
import { DataTable } from '../components/DataTable';
import { useNotify } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { deliveryStatusLabel, formatDateTime, templateLabel } from '../format';
import { isAmbiguous, readMutationRecord } from '../operations/reconcileMutation';

type ReceiptStatus = 'queued' | 'sent' | 'failed';
type Retry = { delivery: EmailDelivery; operationId: string; receiptPath: string };

/** Email delivery failures are shown here only (FR-038a). */
export function EmailDeliveries() {
  const filterId = useId();
  const [status, setStatus] = useState('failed');
  const list = usePagedList<EmailDelivery>(
    status === '' ? '/email-deliveries' : `/email-deliveries?status=${status}`,
    status === '' ? 'all email deliveries' : `${status} email deliveries`,
  );
  const retry = useAction();
  const [busyId, setBusyId] = useState<string | null>(null);
  const [receipts, setReceipts] = useState<Retry[]>([]);

  const retryDelivery = async (delivery: EmailDelivery) => {
    const operationId = crypto.randomUUID();
    const receiptPath = `/email-deliveries/${delivery.id}/retries/${operationId}`;
    setBusyId(delivery.id);
    await retry.run(async () => {
      try {
        await api(`/email-deliveries/${delivery.id}/retry?operationId=${operationId}`, { method: 'POST' });
      } catch (caught) {
        if (!isAmbiguous(caught)) {
          throw caught;
        }
        setReceipts((current) => [...current, { delivery, operationId, receiptPath }]);
        const data = await readMutationRecord<{ status: ReceiptStatus }>(receiptPath);
        list.reload();
        return `The email retry for ${delivery.recipient} is ${data.status}.`;
      }
      setReceipts((current) => [...current, { delivery, operationId, receiptPath }]);
      list.reload();
      return `The email to ${delivery.recipient} is queued again.`;
    }, `Retry email to ${delivery.recipient}`);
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
            ? 'No failed email deliveries need your attention.'
            : 'There are no email deliveries to show.'
        }
        columns={[
          { header: 'Recipient', cell: (d) => d.recipient },
          { header: 'Email', cell: (d) => templateLabel(d.template) },
          { header: 'Status', cell: (d) => deliveryStatusLabel(d.status) },
          { header: 'Attempts', cell: (d) => String(d.attemptCount) },
          {
            header: 'Last error',
            cell: (d) =>
              d.lastError === 'Delivery uncertain' ? (
                <>
                  <strong>Delivery uncertain</strong>. The mail relay may have accepted it. Check with the recipient
                  before retrying to avoid sending a duplicate.
                </>
              ) : (
                (d.lastError ?? '—')
              ),
          },
          { header: 'Created', cell: (d) => formatDateTime(d.createdAt) },
          {
            header: 'Actions',
            cell: (d) =>
              d.status === 'failed' ? (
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
      {receipts.length > 0 && (
        <section aria-label="Email retry receipts">
          <h2>Email retry receipts</h2>
          {receipts.map((receipt) => (
            <RetryReceipt key={receipt.operationId} receipt={receipt} onRead={list.reload} />
          ))}
        </section>
      )}
    </>
  );
}

function RetryReceipt({ receipt, onRead }: { receipt: Retry; onRead: () => void }) {
  const check = useAction();
  const notify = useNotify();
  const [status, setStatus] = useState<ReceiptStatus | null>(null);
  const result = useId();
  const read = async () => {
    const success = await check.run(async () => {
      const { data } = await api<{ status: ReceiptStatus }>(receipt.receiptPath, { signal: AbortSignal.timeout(5000) });
      setStatus(data.status);
      onRead();
      if (data.status === 'failed') {
        notify(
          'error',
          `The email retry for ${receipt.delivery.recipient} failed. Check the failed deliveries before trying again.`,
        );
        return undefined;
      }
      return `The email retry for ${receipt.delivery.recipient} is ${data.status}.`;
    }, `Check retry for ${receipt.delivery.recipient}`);
    if (success) {
      document.getElementById(result)?.focus();
    }
  };
  return (
    <div>
      <p id={result} tabIndex={-1}>
        {receipt.delivery.recipient}:{' '}
        {status === null ? 'Check the receipt to confirm delivery status.' : deliveryStatusLabel(status)}
      </p>
      {status !== 'sent' && status !== 'failed' && (
        <PendingButton type="button" pending={check.pending} pendingLabel="Checking…" onClick={() => void read()}>
          Check retry status
        </PendingButton>
      )}
    </div>
  );
}
