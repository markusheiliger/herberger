import { useId, useState } from 'react';
import { Link } from 'react-router-dom';
import type { ManagedAnalysis } from '../api/types';
import { DataTable } from '../components/DataTable';
import { PageTitle } from '../components/PageTitle';
import { usePagedList } from '../components/usePagedList';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';

/**
 * Club-wide processing status (FR-011, FR-033): where each requested analysis stands, when it last changed and
 * why it failed. Coaches request and review analyses in the Client.
 */
export function Analyses() {
  const filterId = useId();
  const [stage, setStage] = useState('');
  const list = usePagedList<ManagedAnalysis>(stage === '' ? '/analyses' : `/analyses?stage=${stage}`);

  return (
    <>
      <PageTitle title="Processing status" />
      <p>
        Processing that coaches requested in the Client. Staff Managers have up to three attempts per step. Manage
        stored results on the <Link to="/media">Media</Link> page.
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
                      {artifactKindLabel(artifact.kind)} ({formatBytes(artifact.sizeBytes)})
                    </li>
                  ))}
                </ul>
              ),
          },
        ]}
      />
    </>
  );
}
