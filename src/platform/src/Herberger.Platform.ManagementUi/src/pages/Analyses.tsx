import { useId, useState } from 'react';
import { api } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact, MediaDeletion } from '../api/types';
import { useBackgroundOperations } from '../components/BackgroundOperations';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';

interface Deleting {
  analysis: ManagedAnalysis;
  artifact: ManagedArtifact;
}

const analysisKey = (analysis: ManagedAnalysis) => analysis.id;

/**
 * Club-wide processing status (FR-011, FR-033): where each requested analysis stands, when it last changed and
 * why it failed. Coaches request and review analyses in the Client; administrators only watch and clean up here.
 */
export function Analyses() {
  const filterId = useId();
  const [stage, setStage] = useState('');
  const list = usePagedList(stage === '' ? '/analyses' : `/analyses?stage=${stage}`, analysisKey);
  const [deleting, setDeleting] = useState<Deleting | null>(null);
  const { submit, operations } = useBackgroundOperations();
  const remove = useAction();

  const confirmDelete = async () => {
    const target = deleting;
    if (target === null) {
      return;
    }
    const { analysis, artifact } = target;
    const ok = await remove.run(async () => {
      const label = `${artifactKindLabel(artifact.kind)} of ${analysis.videoFileName}`;
      const id = crypto.randomUUID();
      await submit(
        { kind: 'media', id, label, resourceId: artifact.id },
        () =>
          api<MediaDeletion>(`/artifacts/${artifact.id}?operationId=${id}`, {
            method: 'DELETE',
            ifMatch: artifact.version,
          }),
        ({ data }) => ({ kind: 'media', id, progress: data, label, resourceId: artifact.id }),
      );
      if (analysis.stage === 'waiting' || analysis.stage === 'detecting' || analysis.stage === 'rendering') {
        list.reload();
      } else {
        list.replace({ ...analysis, artifacts: analysis.artifacts.filter((a) => a.id !== artifact.id) }, (a) => a.id);
      }
      return `${label} was removed from coach access. Storage cleanup is queued.`;
    });
    setDeleting(null);
    if (!ok) {
      list.reload();
    }
  };

  return (
    <>
      <PageTitle title="Processing status" />
      <p>
        Processing that coaches requested in the Client. Staff Managers do the work. Each job can be attempted up to
        three times before it is reported as failed.
      </p>
      <div className="field">
        <label htmlFor={filterId}>Show</label>
        <select id={filterId} value={stage} onChange={(e) => setStage(e.target.value)}>
          <option value="">Everything</option>
          <option value="waiting">Waiting for a Staff Manager</option>
          <option value="detecting">Detecting</option>
          <option value="rendering">Rendering</option>
          <option value="completed">Completed</option>
          <option value="failed">Failed</option>
          <option value="withdrawn">Withdrawn</option>
        </select>
      </div>
      <DataTable
        caption="Processing requests of the club"
        list={list}
        rowKey={analysisKey}
        empty={
          stage === ''
            ? 'Nothing has been processed yet. Coaches request processing in the Client.'
            : 'Nothing is in this stage.'
        }
        columns={[
          { header: 'File', cell: (a) => a.videoFileName },
          { header: 'Match', cell: (a) => a.matchTitle },
          { header: 'Team', cell: (a) => a.teamName },
          { header: 'Requested by', cell: (a) => a.requestedByName },
          { header: 'Stage', cell: (a) => stageLabel(a.stage) },
          { header: 'Last change', cell: (a) => formatDateTime(a.stageChangedAt) },
          { header: 'Reason', cell: (a) => a.failureReason ?? '—' },
          {
            header: 'Results',
            cell: (a) =>
              a.artifacts.length === 0 ? (
                '—'
              ) : (
                <ul className="plain">
                  {a.artifacts.map((artifact) => (
                    <li key={artifact.id}>
                      {artifactKindLabel(artifact.kind)} ({formatBytes(artifact.sizeBytes)}){' '}
                      <button
                        type="button"
                        className="danger"
                        aria-label={`Delete ${artifactKindLabel(artifact.kind).toLowerCase()} of ${a.videoFileName}`}
                        disabled={operations.some(
                          (op) => op.kind === 'media' && op.resourceId === artifact.id && !op.unconfirmed,
                        )}
                        onClick={() => setDeleting({ analysis: a, artifact })}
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
        open={deleting !== null}
        title="Delete results"
        message={`Delete the ${artifactKindLabel(deleting?.artifact.kind ?? '').toLowerCase()} of ${deleting?.analysis.videoFileName ?? ''} (${deleting?.analysis.matchTitle ?? ''})? Coaches lose access immediately. The stored file is removed in the background. Processing that is still running for this analysis is stopped. This can't be undone.`}
        confirmLabel="Delete results"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
