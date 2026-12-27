import { useEffect, useId, useLayoutEffect, useRef, useState, type Ref } from 'react';
import { Link, useParams } from 'react-router';
import { boundedRequest } from '../api/boundedRequest';
import { ApiError, isAccessDenial } from '../api/client';
import type { ManagedAnalysis } from '../api/types';
import { AccessDeniedNotice } from '../components/AccessDeniedNotice';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { artifactKindLabel, formatBytes, formatDateTime, stageLabel } from '../format';

type AnalysisState =
  | { kind: 'loading' | 'retrying' | 'missing' | 'failed' }
  | { kind: 'denied'; error: ApiError }
  | { kind: 'loaded'; analysis: ManagedAnalysis; refresh?: 'failed' | 'retrying'; announcement?: string };

const refreshInterval = 1500;

export function AnalysisDetails() {
  const { id } = useParams();
  return <AnalysisDetailsPage key={id} id={id ?? ''} />;
}

function AnalysisDetailsPage({ id }: { id: string }) {
  const [state, setState] = useState<AnalysisState>({ kind: 'loading' });
  const retryLoad = useRef<(() => void) | null>(null);
  const retry = useRef<HTMLButtonElement>(null);
  const title = useRef<HTMLHeadingElement>(null);
  const summary = useRef<HTMLHeadingElement>(null);
  const removedFocus = useRef<HTMLElement | null>(null);

  useLayoutEffect(() => {
    const element = removedFocus.current;
    removedFocus.current = null;
    if (element !== null && !element.isConnected && document.activeElement === document.body) {
      (summary.current ?? title.current)?.focus();
    }
  }, [state]);

  useEffect(() => {
    let analysis: ManagedAnalysis | undefined;
    let request: AbortController | undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let active = true;
    let manuallyRetrying = false;
    const path = `/analyses/${encodeURIComponent(id)}`;
    const finish = (result: AnalysisState) => {
      const stillRetryable = result.kind === 'failed' || (result.kind === 'loaded' && result.refresh === 'failed');
      if (!stillRetryable && document.activeElement === retry.current) {
        removedFocus.current = retry.current;
      } else if (result.kind !== 'loaded' && document.activeElement === summary.current) {
        removedFocus.current = summary.current;
      }
      setState(result);
    };
    const schedule = () => {
      timer = setTimeout(() => void read(), refreshInterval);
    };
    async function read() {
      request = new AbortController();
      try {
        const { data } = await boundedRequest<ManagedAnalysis>(path, request);
        if (!active) return;
        const result: AnalysisState = { kind: 'loaded', analysis: data };
        if (manuallyRetrying) {
          result.announcement = analysis === undefined ? 'Analysis loaded.' : 'Analysis updated.';
        }
        analysis = data;
        finish(result);
        if (data.stage === 'waiting' || data.stage === 'detecting' || data.stage === 'rendering') schedule();
      } catch (error) {
        if (!active) return;
        if (isAccessDenial(error)) {
          analysis = undefined;
          finish({ kind: 'denied', error });
        } else if (error instanceof ApiError && error.status === 404) {
          analysis = undefined;
          finish({ kind: 'missing' });
        } else if (analysis === undefined) {
          finish({ kind: 'failed' });
        } else {
          finish({ kind: 'loaded', analysis, refresh: 'failed' });
          schedule();
        }
      } finally {
        request = undefined;
        manuallyRetrying = false;
      }
    }
    retryLoad.current = () => {
      if (manuallyRetrying) return;
      manuallyRetrying = true;
      setState(analysis === undefined ? { kind: 'retrying' } : { kind: 'loaded', analysis, refresh: 'retrying' });
      // A manual retry either replaces the next scheduled read or joins a refresh already in progress.
      clearTimeout(timer);
      if (request === undefined) void read();
    };
    void read();
    return () => {
      active = false;
      retryLoad.current = null;
      clearTimeout(timer);
      request?.abort();
    };
  }, [id]);

  const refresh = state.kind === 'loaded' ? state.refresh : undefined;
  const retrying = state.kind === 'retrying' || refresh === 'retrying';
  return (
    <>
      <PageTitle title="Analysis details" ref={title} />
      <p>
        <Link className="standalone-link" to="/analyses">
          Back to Processing
        </Link>
      </p>
      <div role="status">
        {(state.kind === 'loading' || state.kind === 'retrying') && <p>Loading the analysis…</p>}
        {refresh === 'retrying' && <p>Refreshing the analysis…</p>}
        {state.kind === 'loaded' && state.announcement && <p>{state.announcement}</p>}
      </div>
      {state.kind === 'missing' && (
        <p role="alert">This analysis is no longer available. Check the link or look for it in Processing.</p>
      )}
      {state.kind === 'denied' && <AccessDeniedNotice error={state.error} resource="this analysis" />}
      {state.kind === 'failed' && (
        <p role="alert">The analysis could not be loaded. Check your connection and try again.</p>
      )}
      {refresh === 'failed' && (
        <p role="alert">The analysis could not be refreshed. Check your connection and try again.</p>
      )}
      {(state.kind === 'failed' || refresh === 'failed' || retrying) && (
        <PendingButton
          ref={retry}
          type="button"
          pending={retrying}
          pendingLabel="Retrying…"
          onClick={() => retryLoad.current?.()}
        >
          Try again
        </PendingButton>
      )}
      {state.kind === 'loaded' && <AnalysisSummary analysis={state.analysis} headingRef={summary} />}
    </>
  );
}

function AnalysisSummary({ analysis, headingRef }: { analysis: ManagedAnalysis; headingRef: Ref<HTMLHeadingElement> }) {
  const artifactsHeading = useId();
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
        <dd>
          <span aria-live="polite">{analysis.stage !== 'failed' && stageLabel(analysis.stage)}</span>
          <span aria-live="assertive">{analysis.stage === 'failed' && stageLabel(analysis.stage)}</span>
        </dd>
        <dt>Last change</dt>
        <dd>{formatDateTime(analysis.stageChangedAt)}</dd>
        {analysis.failureReason && (
          <>
            <dt>Reason</dt>
            <dd>{analysis.failureReason}</dd>
          </>
        )}
      </dl>
      <h2 id={artifactsHeading}>Artifacts</h2>
      {analysis.artifacts.length === 0 ? (
        <p>There are no artifacts for this analysis.</p>
      ) : (
        <ul aria-labelledby={artifactsHeading}>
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
