import { useId, useState } from 'react';
import type { ManagedAnalysis, ManagedArtifact } from '../api/types';
import { DataTable } from '../components/DataTable';
import { PageTitle } from '../components/PageTitle';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';
import { ArtifactDeletionDialog } from './Media';

interface Deleting {
  analysis: ManagedAnalysis;
  artifact: ManagedArtifact;
}

/**
 * Club-wide processing status (FR-011, FR-033): where each requested analysis stands, when it last changed and
 * why it failed. Coaches request and review analyses in the Client; administrators only watch and clean up here.
 */
export function Analyses() {
  const filterId = useId();
  const [stage, setStage] = useState('');
  const list = usePagedList<ManagedAnalysis>(
    stage === '' ? '/analyses' : `/analyses?stage=${stage}`,
    stage === '' ? 'all processing requests' : `processing requests (${stageLabel(stage)})`,
  );
  const [deleting, setDeleting] = useState<Deleting | null>(null);

  return (
    <>
      <PageTitle title="Processing status" />
      <p>
        Processing that coaches requested in the Client. Staff Managers claim jobs and Staff Containers do the work. A
        failed step is retried up to three times before it is reported as failed.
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
        rowKey={(a) => a.id}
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
          {
            header: 'Last change',
            cell: (a) => <time dateTime={a.stageChangedAt}>{formatDateTime(a.stageChangedAt)}</time>,
          },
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
      <ArtifactDeletionDialog
        target={deleting}
        onClose={() => setDeleting(null)}
        onDeleted={(analysis, artifact) =>
          list.update(
            (a) => a.id === analysis.id,
            (current) => ({
              ...current,
              artifacts: current.artifacts.filter((a) => a.id !== artifact.id),
            }),
          )
        }
        onConflict={list.reload}
      />
    </>
  );
}
