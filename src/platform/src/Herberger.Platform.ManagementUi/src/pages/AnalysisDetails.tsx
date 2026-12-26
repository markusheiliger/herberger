import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router';
import { boundedRequest } from '../api/boundedRequest';
import { ApiError } from '../api/client';
import type { ManagedAnalysis } from '../api/types';
import { PageTitle } from '../components/PageTitle';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';

type AnalysisState =
  { kind: 'loading' } | { kind: 'loaded'; analysis: ManagedAnalysis } | { kind: 'missing' } | { kind: 'failed' };

export function AnalysisDetails() {
  const { id } = useParams();
  return <AnalysisDetailsPage key={id} id={id ?? ''} />;
}

function AnalysisDetailsPage({ id }: { id: string }) {
  const [state, setState] = useState<AnalysisState>({ kind: 'loading' });
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    let active = true;
    void boundedRequest<ManagedAnalysis>(`/analyses/${encodeURIComponent(id)}`, controller).then(
      ({ data }) => {
        if (active) setState({ kind: 'loaded', analysis: data });
      },
      (error: unknown) => {
        if (active) setState({ kind: error instanceof ApiError && error.status === 404 ? 'missing' : 'failed' });
      },
    );
    return () => {
      active = false;
      controller.abort();
    };
  }, [id, attempt]);

  return (
    <>
      <PageTitle title="Analysis details" />
      <p>
        <Link to="/analyses">Back to Processing</Link>
      </p>
      {state.kind === 'loading' && <p role="status">Loading the analysis…</p>}
      {state.kind === 'missing' && (
        <p role="alert">This analysis is no longer available. Check the link or look for it in Processing.</p>
      )}
      {state.kind === 'failed' && (
        <>
          <p role="alert">The analysis could not be loaded. Check your connection and try again.</p>
          <button
            type="button"
            onClick={() => {
              setState({ kind: 'loading' });
              setAttempt((current) => current + 1);
            }}
          >
            Try again
          </button>
        </>
      )}
      {state.kind === 'loaded' && <AnalysisSummary analysis={state.analysis} />}
    </>
  );
}

function AnalysisSummary({ analysis }: { analysis: ManagedAnalysis }) {
  return (
    <>
      <h2>{analysis.videoFileName}</h2>
      <dl>
        <dt>Match</dt>
        <dd>{analysis.matchTitle}</dd>
        <dt>Team</dt>
        <dd>{analysis.teamName}</dd>
        <dt>Requested by</dt>
        <dd>{analysis.requestedByName}</dd>
        <dt>Stage</dt>
        <dd>{stageLabel(analysis.stage)}</dd>
        <dt>Last change</dt>
        <dd>{formatDateTime(analysis.stageChangedAt)}</dd>
        {analysis.failureReason && (
          <>
            <dt>Reason</dt>
            <dd>{analysis.failureReason}</dd>
          </>
        )}
      </dl>
      <h2>Results</h2>
      {analysis.artifacts.length === 0 ? (
        <p>There are no results for this analysis.</p>
      ) : (
        <ul>
          {analysis.artifacts.map((artifact) => (
            <li key={artifact.id}>
              {artifactKindLabel(artifact.kind)} ({formatBytes(artifact.sizeBytes)})
            </li>
          ))}
        </ul>
      )}
    </>
  );
}
