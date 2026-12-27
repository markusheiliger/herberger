import { useId, useRef, useState } from 'react';
import { api } from '../api/client';
import type { ManagedAnalysis, ManagedArtifact, MediaDeletion } from '../api/types';
import { useMediaDeletions, useOperationListDenial } from '../components/BackgroundOperations';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';

interface Deleting {
  analysis: ManagedAnalysis;
  artifact: ManagedArtifact;
  receiptId: string | undefined;
}

const analysisKey = (analysis: ManagedAnalysis) => analysis.id;

/**
 * Club-wide processing status (FR-011, FR-033): where each requested analysis stands, when it last changed and
 * why it failed. Coaches request and review analyses in the Client; administrators only watch and clean up here.
 */
export function Analyses() {
  const filterId = useId();
  const [stage, setStage] = useState('');
  const onAccessDenied = useOperationListDenial('artifact');
  const list = usePagedList(stage === '' ? '/analyses' : `/analyses?stage=${stage}`, {
    key: analysisKey,
    live: true,
    announceFilterChanges: true,
    onAccessDenied,
  });
  const [deleting, setDeleting] = useState<Deleting | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const { submit, hidden, blocked, retryId } = useMediaDeletions(list.reload);
  const remove = useAction();

  const retryWithdrawn = deleting?.receiptId !== undefined && retryId(deleting.artifact.id) !== deleting.receiptId;
  if (deleting !== null && (list.accessDenied || (retryWithdrawn && !remove.pending))) {
    setDeleting(null);
  }

  const confirmDelete = async () => {
    const target = deleting;
    if (target === null || list.accessDenied || retryWithdrawn) {
      return;
    }
    const { analysis, artifact, receiptId } = target;
    const ok = await remove.run(async () => {
      const label = `${artifactKindLabel(artifact.kind)} of ${analysis.videoFileName}`;
      const id = receiptId ?? crypto.randomUUID();
      await submit(
        { kind: 'media', id, label, resourceId: artifact.id },
        () =>
          api<MediaDeletion>(`/artifacts/${artifact.id}?operationId=${id}`, {
            method: 'DELETE',
            ifMatch: artifact.version,
          }),
        ({ data }) => ({ kind: 'media', id, progress: data, label, resourceId: artifact.id }),
        { kind: 'artifact', analysisId: analysis.id },
        receiptId !== undefined,
      );
    });
    if (!ok) {
      list.reload();
    }
  };

  return (
    <>
      <PageTitle title="Processing status" ref={heading} />
      <p>
        Processing that coaches requested in the Client. Staff Managers supervise the Staff Containers that perform
        detection and rendering. Each job can be attempted up to three times before it is reported as failed.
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
        preserveRowFocus
        list={{
          ...list,
          items: list.items.map((analysis) => ({
            ...analysis,
            artifacts: analysis.artifacts.filter((artifact) => !hidden(artifact.id)),
          })),
        }}
        rowKey={analysisKey}
        empty={
          stage === ''
            ? 'Nothing has been processed yet. Coaches request processing in the Client.'
            : 'Nothing is in this stage. Choose Everything under Show to view all stages.'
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
            header: 'Artifacts',
            cell: (a) =>
              a.artifacts.length === 0 ? (
                'No artifacts'
              ) : (
                <ul className="plain">
                  {a.artifacts.map((artifact) => {
                    const receiptId = retryId(artifact.id);
                    const action = receiptId ? 'Retry deletion' : 'Delete';
                    return (
                      <li key={artifact.id}>
                        {artifactKindLabel(artifact.kind)} ({formatBytes(artifact.sizeBytes)}){' '}
                        <button
                          key={action}
                          type="button"
                          className="danger"
                          aria-label={`${action} ${artifactKindLabel(artifact.kind).toLowerCase()} of ${a.videoFileName}`}
                          disabled={remove.pending || blocked(artifact.id)}
                          onClick={() => setDeleting({ analysis: a, artifact, receiptId })}
                        >
                          {action}
                        </button>
                      </li>
                    );
                  })}
                </ul>
              ),
          },
        ]}
      />
      <ConfirmDialog
        open={deleting !== null}
        focusFallback={heading}
        title="Delete artifact"
        message={`Delete the ${artifactKindLabel(deleting?.artifact.kind ?? '').toLowerCase()} of ${deleting?.analysis.videoFileName ?? ''} (${deleting?.analysis.matchTitle ?? ''})? Coaches lose access immediately. An active analysis is withdrawn immediately and its jobs lose access to the Platform. A remote Staff Container may still be running. Only this artifact's stored file is removed in the background. This can't be undone.`}
        confirmLabel="Delete artifact"
        pendingLabel="Deleting…"
        onConfirm={confirmDelete}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
