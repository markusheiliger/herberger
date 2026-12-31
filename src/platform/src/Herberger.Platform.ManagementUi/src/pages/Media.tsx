import { useState } from 'react';
import { api } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact, ManagedVideo } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { MediaCleanup, useMediaCleanup } from '../components/MediaCleanup';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, inspectionStateLabel } from '../format';

export function DeleteArtifactConfirmation({
  target,
  pending,
  onConfirm,
  onCancel,
}: {
  target: { analysis: ManagedAnalysis; artifact: ManagedArtifact } | null;
  pending: boolean;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const name = target
    ? `${artifactKindLabel(target.artifact.kind).toLowerCase()} of ${target.analysis.videoFileName} (${target.analysis.matchTitle})`
    : '';
  return (
    <ConfirmDialog
      open={target !== null}
      title="Delete results"
      message={`Delete the ${name}? It is removed from storage and coaches can no longer open it. This processing request is stopped if it is still running. This can't be undone.`}
      confirmLabel="Delete results"
      pending={pending}
      pendingLabel="Deleting…"
      onConfirm={onConfirm}
      onCancel={onCancel}
    />
  );
}

/** Media administration (FR-026): see the club's videos and delete one with its stored files. */
export function Media() {
  const list = usePagedList<ManagedVideo>('/videos');
  const [deleting, setDeleting] = useState<ManagedVideo | null>(null);
  const cleanup = useMediaCleanup();
  const remove = useAction();

  const confirmDelete = async () => {
    const video = deleting;
    if (video === null) {
      return;
    }
    const ok = await remove.run(async () => {
      const { location } = await api(`/videos/${video.id}`, { method: 'DELETE', ifMatch: video.version });
      list.remove((v) => v.id === video.id);
      return `${video.originalFileName} is hidden. ${cleanup.track(location, video.originalFileName)}`;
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
        Videos that coaches uploaded for their matches. Deleting a video removes it and its prepared copy from storage.
        To hide a match&apos;s videos without deleting them, a coach archives the match in the Client.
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
      <MediaCleanup receipts={cleanup.receipts} />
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
