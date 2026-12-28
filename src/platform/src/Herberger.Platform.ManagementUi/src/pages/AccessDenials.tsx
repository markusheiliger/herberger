import type { AccessDenial } from '../api/types';
import { DataTable } from '../components/DataTable';
import { PageTitle } from '../components/PageTitle';
import { usePagedList } from '../components/usePagedList';
import { callerKindLabel, denialReasonLabel, formatDateTime } from '../format';

/** The Access Denial audit trail (FR-005). Entries are kept for 90 days. */
export function AccessDenials() {
  const list = usePagedList<AccessDenial>('/access-denials', 'access denials');
  return (
    <>
      <PageTitle title="Access denials" />
      <p>Requests the Platform refused in the last 90 days, oldest first.</p>
      <DataTable
        caption="Access denials"
        list={list}
        rowKey={(d) => d.id}
        empty="No requests were refused in the last 90 days."
        columns={[
          { header: 'Time', cell: (d) => formatDateTime(d.occurredAt) },
          { header: 'Caller', cell: (d) => callerKindLabel(d.callerKind) },
          { header: 'Operation', cell: (d) => <code>{d.operation}</code> },
          { header: 'Reason', cell: (d) => denialReasonLabel(d.reason) },
        ]}
      />
    </>
  );
}
