import { useEffect, useState } from 'react';
import { api, ApiError } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact, ManagedVideo } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, inspectionStateLabel } from '../format';
import { reconcileMutation } from '../operations/reconcileMutation';

interface DeletionProgress {
  id: string;
  status: string;
  discovering: boolean;
  totalObjects: number;
  remainingObjects: number;
}

export function ArtifactDeletionDialog({
  target,
  onClose,
  onDeleted,
  onConflict,
}: {
  target: { analysis: ManagedAnalysis; artifact: ManagedArtifact } | null;
  onClose: () => void;
  onDeleted: (analysis: ManagedAnalysis, artifact: ManagedArtifact) => void;
  onConflict: () => void;
}) {
  const [cleanups, setCleanups] = useState<{ file: string; progress: DeletionProgress }[]>([]);
  const remove = useAction();
  const confirmDelete = async () => {
    if (target === null) {
      return;
    }
    const { analysis, artifact } = target;
    const label = `${artifactKindLabel(artifact.kind)} of ${analysis.videoFileName}`;
    await remove.run(async () => {
      const path = `/artifacts/${artifact.id}`;
      const data = await deleteMedia(path, artifact.version, onConflict);
      setCleanups((current) => [...current, { file: label, progress: data }]);
      onDeleted(analysis, artifact);
      return `${label} is hidden from coaches. Storage cleanup has started.`;
    }, `Delete ${label}`);
    onClose();
  };

  return (
    <>
      {cleanups.length > 0 ? (
        <section aria-label="Storage cleanup">
          <h2>Storage cleanup</h2>
          {cleanups.map(({ file, progress }) => (
            <CleanupStatus key={progress.id} file={file} initial={progress} />
          ))}
        </section>
      ) : null}
      <ConfirmDialog
        open={target !== null}
        title="Delete results"
        message={`Delete the ${artifactKindLabel(target?.artifact.kind ?? '').toLowerCase()} of ${target?.analysis.videoFileName ?? ''} (${target?.analysis.matchTitle ?? ''})? Coaches can no longer open these results, and their removal from storage will be tracked separately. Any processing still running for this analysis stops. This can't be undone.`}
        confirmLabel="Delete results"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDelete()}
        onCancel={onClose}
      />
    </>
  );
}

/** Media administration (FR-026): see the club's videos and delete one with its stored files. */
export function Media() {
  const list = usePagedList<ManagedVideo>('/videos', 'videos');
  const [deleting, setDeleting] = useState<ManagedVideo | null>(null);
  const [cleanups, setCleanups] = useState<{ file: string; progress: DeletionProgress }[]>([]);
  const remove = useAction();

  const confirmDelete = async () => {
    const video = deleting;
    if (video === null) {
      return;
    }
    await remove.run(async () => {
      const data = await deleteMedia(`/videos/${video.id}`, video.version, list.reload);
      setCleanups((current) => [...current, { file: video.originalFileName, progress: data }]);
      list.remove((v) => v.id === video.id);
      return `${video.originalFileName} is hidden from coaches. Storage cleanup has started.`;
    }, `Delete ${video.originalFileName}`);
    setDeleting(null);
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
      {cleanups.length > 0 ? (
        <section aria-labelledby="media-cleanup">
          <h2 id="media-cleanup">Storage cleanup</h2>
          {cleanups.map(({ file, progress }) => (
            <CleanupStatus key={progress.id} file={file} initial={progress} />
          ))}
        </section>
      ) : null}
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

function deleteMedia(path: string, version: number, onConflict: () => void): Promise<DeletionProgress> {
  return reconcileMutation(async () => {
    try {
      return (await api<DeletionProgress>(path, { method: 'DELETE', ifMatch: version })).data;
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) {
        onConflict();
      }
      throw error;
    }
  }, `${path}/deletion`);
}

function CleanupStatus({ file, initial }: { file: string; initial: DeletionProgress }) {
  const [progress, setProgress] = useState(initial);
  const [unavailable, setUnavailable] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    const refresh = async () => {
      try {
        const { data } = await api<DeletionProgress>(`/media-deletions/${initial.id}`, { signal: controller.signal });
        if (controller.signal.aborted) {
          return;
        }
        setUnavailable(false);
        setProgress(data);
        if (data.status === 'completed') {
          return;
        }
      } catch {
        if (controller.signal.aborted) {
          return;
        }
        setUnavailable(true);
      }
      timer = setTimeout(() => void refresh(), 5000);
    };
    void refresh();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [initial.id]);

  return (
    <p aria-live="polite">
      <strong>{file}:</strong>{' '}
      {unavailable
        ? 'Cleanup status is unavailable. It will be checked again automatically.'
        : progress.status === 'completed'
          ? 'Storage cleanup is complete.'
          : `${progress.totalObjects - progress.remainingObjects} of ${progress.totalObjects} files removed.${
              progress.discovering ? ' Looking for more stored files.' : ''
            }${
              progress.status === 'retrying'
                ? ' Cleanup will retry automatically. Contact the Platform operator if retrying continues.'
                : ''
            }`}
    </p>
  );
}
