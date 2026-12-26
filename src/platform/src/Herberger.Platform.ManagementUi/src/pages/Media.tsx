import { useRef, useState } from 'react';
import { Link } from 'react-router';
import { api } from '../api/client';
import type { ManagedVideo, MediaDeletion } from '../api/types';
import { useMediaDeletions, useOperationListDenial } from '../components/BackgroundOperations';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { formatBytes, formatDateTime, inspectionStateLabel } from '../format';

/** Media administration (FR-026): see the club's videos and delete one with its stored files. */
export function Media() {
  const onAccessDenied = useOperationListDenial('video');
  const list = usePagedList<ManagedVideo>('/videos', { onAccessDenied });
  const [deleting, setDeleting] = useState<{ video: ManagedVideo; receiptId: string | undefined } | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const { submit, hidden, blocked, retryId } = useMediaDeletions(list.reload);
  const remove = useAction();

  const retryWithdrawn = deleting?.receiptId !== undefined && retryId(deleting.video.id) !== deleting.receiptId;
  if (deleting !== null && (list.accessDenied || (retryWithdrawn && !remove.pending))) {
    setDeleting(null);
  }

  const confirmDelete = async () => {
    if (deleting === null || list.accessDenied || retryWithdrawn) {
      return;
    }
    const { video, receiptId } = deleting;
    const ok = await remove.run(async () => {
      const label = video.originalFileName;
      const id = receiptId ?? crypto.randomUUID();
      await submit(
        { kind: 'media', id, label, resourceId: video.id },
        () => api<MediaDeletion>(`/videos/${video.id}?operationId=${id}`, { method: 'DELETE', ifMatch: video.version }),
        ({ data }) => ({ kind: 'media', id, progress: data, label, resourceId: video.id }),
        { kind: 'video' },
        receiptId !== undefined,
      );
    });
    if (!ok) {
      // The video may have changed or been deleted meanwhile; show the current list next to the error notice.
      list.reload();
    }
  };

  return (
    <>
      <PageTitle title="Media" ref={heading} />
      <p>
        Videos that coaches uploaded for their matches. Deleting a video hides it from coaches immediately and queues
        removal of its stored files and processing results.{' '}
        <Link to="/analyses">Delete an individual artifact in Processing</Link>. To hide a match&apos;s videos without
        deleting them, a coach archives the match in the Client.
      </p>
      <DataTable
        caption="Videos of the club"
        preserveRowFocus
        list={{ ...list, items: list.items.filter((video) => !hidden(video.id)) }}
        rowKey={(v) => v.id}
        empty="There are no videos yet. Coaches upload them with the Client."
        columns={[
          { header: 'File', cell: (v) => v.originalFileName },
          { header: 'Match', cell: (v) => v.matchTitle },
          { header: 'Team', cell: (v) => v.teamName },
          { header: 'Status', cell: (v) => inspectionStateLabel(v.inspectionState) },
          { header: 'Size', cell: (v) => formatBytes(v.sizeBytes) },
          { header: 'Uploaded', cell: (v) => formatDateTime(v.createdAt) },
          {
            header: 'Actions',
            cell: (v) => {
              const receiptId = retryId(v.id);
              const action = receiptId ? 'Retry deletion' : 'Delete video';
              return (
                <button
                  key={action}
                  type="button"
                  className="danger"
                  aria-label={`${action} ${v.originalFileName} of ${v.matchTitle}`}
                  disabled={remove.pending || blocked(v.id)}
                  onClick={() => setDeleting({ video: v, receiptId })}
                >
                  {action}
                </button>
              );
            },
          },
        ]}
      />
      <ConfirmDialog
        open={deleting !== null}
        focusFallback={heading}
        title="Delete video"
        message={`Delete ${deleting?.video.originalFileName ?? ''} of ${deleting?.video.matchTitle ?? ''} (${deleting?.video.teamName ?? ''})? Coaches lose access immediately. Any active analyses are withdrawn, and their jobs lose Platform access immediately. The video, its prepared copy and its processing results are removed from storage in the background. This can't be undone.`}
        confirmLabel="Delete video"
        pendingLabel="Deleting…"
        onConfirm={confirmDelete}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
