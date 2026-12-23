import { useId, useState } from 'react';
import { api, ApiError } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact } from '../api/types';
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

/**
 * Club-wide processing status (FR-011, FR-033): where each requested analysis stands, when it last changed and
 * why it failed. Coaches request and review analyses in the Client; administrators only watch and clean up here.
 */
export function Analyses() {
  const filterId = useId();
  const [stage, setStage] = useState('');
  const list = usePagedList<ManagedAnalysis>(stage === '' ? '/analyses' : `/analyses?stage=${stage}`);
  const [deleting, setDeleting] = useState<Deleting | null>(null);
  const remove = useAction();

  const confirmDelete = async () => {
    const target = deleting;
    if (target === null) {
      return;
    }
    const { analysis, artifact } = target;
    const ok = await remove.run(async () => {
      await api(`/artifacts/${artifact.id}`, { method: 'DELETE', ifMatch: artifact.version });
      const { data } = await api<ManagedAnalysis | null>(`/analyses/${analysis.id}`);
      if (data?.id !== analysis.id || !Array.isArray(data.artifacts)) {
        throw new ApiError({
          type: 'about:blank',
          title: 'The current analysis could not be read.',
          status: 0,
          detail:
            'The result was deleted, but the current analysis could not be read. Reload the list to check its status.',
        });
      }
      if (stage === '' || data.stage === stage) {
        list.replace(data, (a) => a.id);
      } else {
        list.remove((a) => a.id === analysis.id);
      }
      return `The ${artifactKindLabel(artifact.kind).toLowerCase()} of ${analysis.videoFileName} is no longer available. Storage cleanup is queued.`;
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
        Processing that coaches requested in the Client. Staff Managers do the work. Each processing step has up to
        three attempts in total. If none succeeds, the step is reported as failed.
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
        message={`Delete the ${artifactKindLabel(deleting?.artifact.kind ?? '').toLowerCase()} of ${deleting?.analysis.videoFileName ?? ''} (${deleting?.analysis.matchTitle ?? ''})? Coaches lose access immediately and storage cleanup is queued. Processing that is still running for this video is stopped. This can't be undone.`}
        confirmLabel="Delete results"
        pending={remove.pending}
        pendingLabel="Deleting…"
        onConfirm={() => void confirmDelete()}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
