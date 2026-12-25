import { useState } from 'react';
import { Link } from 'react-router';
import { api } from '../api/client';
import type { ManagedVideo, MediaDeletion } from '../api/types';
import { useBackgroundOperations } from '../components/BackgroundOperations';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { formatBytes, formatDateTime, inspectionStateLabel } from '../format';

/** Media administration (FR-026): see the club's videos and delete one with its stored files. */
export function Media() {
  const list = usePagedList<ManagedVideo>('/videos');
  const [deleting, setDeleting] = useState<ManagedVideo | null>(null);
  const { submit, operations } = useBackgroundOperations();
  const remove = useAction();

  const confirmDelete = async () => {
    const video = deleting;
    if (video === null) {
      return;
    }
    const ok = await remove.run(async () => {
      const label = video.originalFileName;
      const id = crypto.randomUUID();
      await submit(
        { kind: 'media', id, label, resourceId: video.id },
        () => api<MediaDeletion>(`/videos/${video.id}?operationId=${id}`, { method: 'DELETE', ifMatch: video.version }),
        ({ data }) => ({ kind: 'media', id, progress: data, label, resourceId: video.id }),
      );
      list.remove((v) => v.id === video.id);
      return `${label} was removed from coach access. Storage cleanup is queued.`;
    });
    setDeleting(null);
    if (!ok) {
      // The video may have changed or been deleted meanwhile; show the current list next to the error notice.
      list.reload();
    }
  };

  return (
    <>
      <PageTitle title="Media" />
      <p>
        Videos that coaches uploaded for their matches. Deleting a video hides it from coaches immediately and queues
        removal of its stored files and processing results.{' '}
        <Link to="/analyses">Delete an individual artifact in Processing</Link>. To hide a match&apos;s videos without
        deleting them, a coach archives the match in the Client.
      </p>
      <DataTable
        caption="Videos of the club"
        list={list}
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
            cell: (v) => (
              <button
                type="button"
                className="danger"
                aria-label={`Delete video ${v.originalFileName} of ${v.matchTitle}`}
                disabled={operations.some((op) => op.kind === 'media' && op.resourceId === v.id && !op.unconfirmed)}
                onClick={() => setDeleting(v)}
              >
                Delete video
              </button>
            ),
          },
        ]}
      />
      <ConfirmDialog
        open={deleting !== null}
        title="Delete video"
        message={`Delete ${deleting?.originalFileName ?? ''} of ${deleting?.matchTitle ?? ''} (${deleting?.teamName ?? ''})? Coaches lose access immediately. The video, its prepared copy and its processing results are removed from storage in the background. This can't be undone.`}
        confirmLabel="Delete video"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
