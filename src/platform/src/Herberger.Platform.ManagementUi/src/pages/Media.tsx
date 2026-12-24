import { useEffect, useState } from 'react';
import { api } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact, ManagedVideo } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { useNotify } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, inspectionStateLabel } from '../format';

interface MediaDeletion {
  id: string;
  complete: boolean;
}

interface QueuedDeletion {
  id: string;
  label: string;
  success: string;
}

function DeletionProgress({ deletion }: { deletion: QueuedDeletion }) {
  const notify = useNotify();
  const [status, setStatus] = useState<'queued' | 'unconfirmed' | 'complete'>('queued');

  useEffect(() => {
    let active = true;
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      try {
        const { data } = await api<MediaDeletion>(`/media-deletions/${deletion.id}`);
        if (!active) return;
        if (data.complete) {
          setStatus('complete');
          notify('success', deletion.success);
          return;
        }
        setStatus('queued');
      } catch {
        if (!active) return;
        setStatus('unconfirmed');
      }
      timer = setTimeout(() => void poll(), 2000);
    };
    timer = setTimeout(() => void poll(), 2000);
    return () => {
      active = false;
      clearTimeout(timer);
    };
  }, [deletion, notify]);

  return status === 'complete' ? null : (
    <p aria-live="polite">
      {deletion.label} is hidden.{' '}
      {status === 'queued' ? 'Storage removal is queued.' : 'Storage removal could not be confirmed yet.'}
    </p>
  );
}

/** Media administration (FR-026): see the club's videos and delete one with its stored files. */
export function Media() {
  const list = usePagedList<ManagedVideo>('/videos');
  const analyses = usePagedList<ManagedAnalysis>('/analyses');
  const [deleting, setDeleting] = useState<ManagedVideo | null>(null);
  const [deletingArtifact, setDeletingArtifact] = useState<{
    analysis: ManagedAnalysis;
    artifact: ManagedArtifact;
  } | null>(null);
  const remove = useAction();
  const [queued, setQueued] = useState<QueuedDeletion[]>([]);

  const removeMedia = async (path: string, version: number, label: string, success: string) => {
    const { data } = await api<MediaDeletion | undefined>(path, { method: 'DELETE', ifMatch: version });
    if (data !== undefined && !data.complete) {
      setQueued((current) => [...current, { id: data.id, label, success }]);
      return undefined;
    }
    return success;
  };

  const confirmDelete = async () => {
    const video = deleting;
    if (video === null) {
      return;
    }
    const ok = await remove.run(async () => {
      const message = await removeMedia(
        `/videos/${video.id}`,
        video.version,
        video.originalFileName,
        `${video.originalFileName} is deleted.`,
      );
      list.remove((v) => v.id === video.id);
      analyses.reload();
      return message;
    });
    setDeleting(null);
    if (!ok) {
      // The video may have changed or been deleted meanwhile; show the current list next to the error notice.
      list.reload();
    }
  };

  const confirmDeleteArtifact = async () => {
    if (deletingArtifact === null) {
      return;
    }
    const { analysis, artifact } = deletingArtifact;
    const ok = await remove.run(async () => {
      const label = `${artifactKindLabel(artifact.kind)} of ${analysis.videoFileName}`;
      const message = await removeMedia(
        `/artifacts/${artifact.id}`,
        artifact.version,
        label,
        `Deleted the ${artifactKindLabel(artifact.kind).toLowerCase()} of ${analysis.videoFileName}.`,
      );
      analyses.replace({ ...analysis, artifacts: analysis.artifacts.filter((a) => a.id !== artifact.id) }, (a) => a.id);
      return message;
    });
    setDeletingArtifact(null);
    if (!ok) {
      analyses.reload();
    }
  };

  return (
    <>
      <PageTitle title="Media" />
      {queued.map((deletion) => (
        <DeletionProgress key={deletion.id} deletion={deletion} />
      ))}
      <p>
        Videos that coaches uploaded for their matches. Deleting a video removes its files and processing results. To
        hide a match&apos;s videos without deleting them, a coach archives the match in the Client.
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
        message={`Delete ${deleting?.originalFileName ?? ''} of ${deleting?.matchTitle ?? ''} (${deleting?.teamName ?? ''})? Coaches lose access immediately. Removing the video, its prepared copy and processing results from storage may take longer. This can't be undone.`}
        confirmLabel="Delete video"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleting(null)}
      />
      <h2>Processing results</h2>
      <DataTable
        caption="Analysis artifacts"
        list={analyses}
        rowKey={(a) => a.id}
        empty="There are no analysis requests yet."
        columns={[
          { header: 'File', cell: (a) => a.videoFileName },
          { header: 'Match', cell: (a) => a.matchTitle },
          {
            header: 'Artifacts',
            cell: (a) =>
              a.artifacts.length === 0 ? (
                'No results'
              ) : (
                <ul className="plain">
                  {a.artifacts.map((artifact) => (
                    <li key={artifact.id}>
                      {artifactKindLabel(artifact.kind)} ({formatBytes(artifact.sizeBytes)}){' '}
                      <button
                        type="button"
                        className="danger"
                        aria-label={`Delete ${artifactKindLabel(artifact.kind).toLowerCase()} of ${a.videoFileName}`}
                        onClick={() => setDeletingArtifact({ analysis: a, artifact })}
                      >
                        Delete
                      </button>
                    </li>
                  ))}
                </ul>
              ),
          },
        ]}
      />
      <ConfirmDialog
        open={deletingArtifact !== null}
        title="Delete results"
        message={`Delete the ${artifactKindLabel(deletingArtifact?.artifact.kind ?? '').toLowerCase()} of ${deletingArtifact?.analysis.videoFileName ?? ''} (${deletingArtifact?.analysis.matchTitle ?? ''})? Coaches lose access immediately. Removing the file from storage may take longer. If this analysis is still running, it is stopped. This can't be undone.`}
        confirmLabel="Delete results"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDeleteArtifact()}
        onCancel={() => setDeletingArtifact(null)}
      />
    </>
  );
}
