import { useEffect, useLayoutEffect, useRef, useState, type Ref } from 'react';
import { Link, useParams } from 'react-router';
import { boundedRequest } from '../api/boundedRequest';
import { ApiError } from '../api/client';
import type { ManagedAnalysis } from '../api/types';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';

type AnalysisState =
  { kind: 'loading' | 'retrying' | 'missing' | 'failed' } | { kind: 'loaded'; analysis: ManagedAnalysis };

export function AnalysisDetails() {
  const { id } = useParams();
  return <AnalysisDetailsPage key={id} id={id ?? ''} />;
}

function AnalysisDetailsPage({ id }: { id: string }) {
  const [state, setState] = useState<AnalysisState>({ kind: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const retry = useRef<HTMLButtonElement>(null);
  const title = useRef<HTMLHeadingElement>(null);
  const summary = useRef<HTMLHeadingElement>(null);
  const removedRetry = useRef<HTMLButtonElement | null>(null);

  useLayoutEffect(() => {
    const control = removedRetry.current;
    removedRetry.current = null;
    if (control !== null && !control.isConnected && document.activeElement === document.body) {
      (summary.current ?? title.current)?.focus();
    }
  }, [state]);

  useEffect(() => {
    const controller = new AbortController();
    let active = true;
    const finish = (result: AnalysisState) => {
      if (!active) return;
      if (result.kind !== 'failed' && document.activeElement === retry.current) {
        removedRetry.current = retry.current;
      }
      setState(result);
    };
    void boundedRequest<ManagedAnalysis>(`/analyses/${encodeURIComponent(id)}`, controller).then(
      ({ data }) => finish({ kind: 'loaded', analysis: data }),
      (error: unknown) => finish({ kind: error instanceof ApiError && error.status === 404 ? 'missing' : 'failed' }),
    );
    return () => {
      active = false;
      controller.abort();
    };
  }, [id, attempt]);

  const retrying = state.kind === 'retrying';
  return (
    <>
      <PageTitle title="Analysis details" ref={title} />
      <p>
        <Link to="/analyses">Back to Processing</Link>
      </p>
      <div role="status">
        {(state.kind === 'loading' || retrying) && <p>Loading the analysis…</p>}
        {state.kind === 'loaded' && attempt > 0 && <p>Analysis loaded.</p>}
      </div>
      {state.kind === 'missing' && (
        <p role="alert">This analysis is no longer available. Check the link or look for it in Processing.</p>
      )}
      {state.kind === 'failed' && (
        <p role="alert">The analysis could not be loaded. Check your connection and try again.</p>
      )}
      {(state.kind === 'failed' || retrying) && (
        <PendingButton
          ref={retry}
          type="button"
          pending={retrying}
          pendingLabel="Retrying…"
          onClick={() => {
            setState({ kind: 'retrying' });
            setAttempt((current) => current + 1);
          }}
        >
          Try again
        </PendingButton>
      )}
      {state.kind === 'loaded' && <AnalysisSummary analysis={state.analysis} headingRef={summary} />}
    </>
  );
}

function AnalysisSummary({ analysis, headingRef }: { analysis: ManagedAnalysis; headingRef: Ref<HTMLHeadingElement> }) {
  return (
    <>
      <h2 ref={headingRef} tabIndex={-1}>
        {analysis.videoFileName}
      </h2>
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
