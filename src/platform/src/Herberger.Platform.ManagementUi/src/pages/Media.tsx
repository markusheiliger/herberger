import { useState } from 'react';
import { api } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact, ManagedVideo } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, inspectionStateLabel } from '../format';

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

  const confirmDelete = async () => {
    const video = deleting;
    if (video === null) {
      return;
    }
    const ok = await remove.run(async () => {
      await api(`/videos/${video.id}`, { method: 'DELETE', ifMatch: video.version });
      list.remove((v) => v.id === video.id);
      analyses.reload();
      return `${video.originalFileName} is deleted.`;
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
      await api(`/artifacts/${artifact.id}`, { method: 'DELETE', ifMatch: artifact.version });
      analyses.replace({ ...analysis, artifacts: analysis.artifacts.filter((a) => a.id !== artifact.id) }, (a) => a.id);
      return `Deleted the ${artifactKindLabel(artifact.kind).toLowerCase()} of ${analysis.videoFileName}.`;
    });
    setDeletingArtifact(null);
    if (!ok) {
      analyses.reload();
    }
  };

  return (
    <>
      <PageTitle title="Media" />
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
        message={`Delete ${deleting?.originalFileName ?? ''} of ${deleting?.matchTitle ?? ''} (${deleting?.teamName ?? ''})? The video, its prepared copy and its processing results are removed from storage and coaches can no longer see them. This can't be undone.`}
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
        message={`Delete the ${artifactKindLabel(deletingArtifact?.artifact.kind ?? '').toLowerCase()} of ${deletingArtifact?.analysis.videoFileName ?? ''} (${deletingArtifact?.analysis.matchTitle ?? ''})? The file is removed from storage and coaches can no longer open it. If this analysis is still running, it is stopped. This can't be undone.`}
        confirmLabel="Delete results"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDeleteArtifact()}
        onCancel={() => setDeletingArtifact(null)}
      />
    </>
  );
}
