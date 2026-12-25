import { useState } from 'react';
import { Link } from 'react-router';
import { api } from '../api/client';
import type { ManagedVideo } from '../api/types';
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
  const remove = useAction();

  const confirmDelete = async () => {
    const video = deleting;
    if (video === null) {
      return;
    }
    const ok = await remove.run(async () => {
      await api(`/videos/${video.id}`, { method: 'DELETE', ifMatch: video.version });
      list.remove((v) => v.id === video.id);
      return `${video.originalFileName} is deleted.`;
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
        Videos that coaches uploaded for their matches. Deleting a video also removes its prepared copy and processing
        results from storage. <Link to="/analyses">Delete an individual artifact in Processing</Link>. To hide a
        match&apos;s videos without deleting them, a coach archives the match in the Client.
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
        message={`Delete ${deleting?.originalFileName ?? ''} of ${deleting?.matchTitle ?? ''} (${deleting?.teamName ?? ''})? The video, its prepared copy and its processing results are removed from storage and coaches can no longer see them. This can't be undone.`}
        confirmLabel="Delete video"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
