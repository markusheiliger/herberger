import { useId, useLayoutEffect, useRef, useState } from 'react';
import { api, ApiError, isUnconfirmed } from '../api/client';
import type { EmailDelivery } from '../api/types';
import { DataTable } from '../components/DataTable';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { deliveryStatusLabel, formatDateTime, templateLabel } from '../format';

type ReceiptStatus = 'queued' | 'sent' | 'failed';
type RetryReference = { path: string; delivery: EmailDelivery };
type RetryReceipt = RetryReference & ({ status: ReceiptStatus; problem?: never } | { status?: never; problem: string });

/** Email delivery failures are shown here only (FR-038a). */
export function EmailDeliveries() {
  const filterId = useId();
  const [status, setStatus] = useState('failed');
  const list = usePagedList<EmailDelivery>(status === '' ? '/email-deliveries' : `/email-deliveries?status=${status}`, {
    keepRowsOnReload: true,
  });
  const retry = useAction();
  const [busyId, setBusyId] = useState<string | null>(null);
  const [receipts, setReceipts] = useState<RetryReceipt[]>([]);

  const retryDelivery = async (delivery: EmailDelivery) => {
    setBusyId(delivery.id);
    await retry.run(async () => {
      const operationId = crypto.randomUUID();
      const base = `/email-deliveries/${delivery.id}`;
      const receipt = { path: `${base}/retries/${operationId}`, delivery };
      try {
        await api(`${base}/retry?operationId=${operationId}`, { method: 'POST' });
      } catch (error) {
        if (!isUnconfirmed(error)) {
          throw error;
        }
      }
      const result = await readReceipt(receipt);
      setReceipts((current) => [result, ...current]);
      list.reload();
      if (result.problem !== undefined) {
        return undefined;
      }
      if (result.status !== 'queued') {
        return `The email to ${delivery.recipient}: ${deliveryStatusLabel(result.status)}.`;
      }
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
              d.status === 'failed' && !receipts.some((r) => r.delivery.id === d.id && r.status === undefined) ? (
                <PendingButton
                  type="button"
                  pending={retry.pending || list.loading}
                  pendingLabel={retry.pending && busyId === d.id ? 'Retrying…' : 'Please wait…'}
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
      {receipts.length === 0 ? null : (
        <section aria-label="Email retry receipts">
          <h2>Email retries</h2>
          {receipts.map((receipt) => (
            <Receipt
              key={receipt.path}
              initial={receipt}
              onCheck={(updated) => {
                setReceipts((current) => current.map((item) => (item.path === updated.path ? updated : item)));
                list.reload();
              }}
            />
          ))}
        </section>
      )}
    </>
  );
}

async function readReceipt({ delivery, path }: RetryReference): Promise<RetryReceipt> {
  try {
    const { data } = await api<{ status: ReceiptStatus }>(path, { timeoutMs: 5_000 });
    return { delivery, path, status: data.status };
  } catch (error) {
    const problem =
      error instanceof ApiError && error.status === 404
        ? 'No receipt was found. This does not mean the send failed. Check again.'
        : 'The retry could not be checked. Check again.';
    return { delivery, path, problem };
  }
}

function Receipt({ initial, onCheck }: { initial: RetryReceipt; onCheck: (receipt: RetryReceipt) => void }) {
  const [pending, setPending] = useState(false);
  const [checked, setChecked] = useState(false);
  const result = useRef<HTMLParagraphElement>(null);
  useLayoutEffect(() => {
    if (checked && !pending) {
      result.current?.focus();
    }
  }, [checked, pending]);

  const check = async () => {
    setPending(true);
    onCheck(await readReceipt(initial));
    setChecked(true);
    setPending(false);
  };

  return (
    <div>
      <p ref={result} tabIndex={-1} aria-live={initial.problem === undefined ? 'polite' : 'assertive'}>
        {initial.delivery.recipient}: {initial.problem ?? deliveryStatusLabel(initial.status)}
      </p>
      <PendingButton type="button" pending={pending} pendingLabel="Checking…" onClick={() => void check()}>
        Check retry status for {initial.delivery.recipient}
      </PendingButton>
    </div>
  );
}
