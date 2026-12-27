import { useLayoutEffect, useRef, type FocusEvent, type ReactNode } from 'react';
import { FeedbackRegion, ModalFeedback } from './Notices';
import { PendingButton } from './PendingButton';
import type { PagedList } from './usePagedList';

interface Props<T> {
  list: PagedList<T>;
  focusAfterLastPage: () => void;
  feedbackCaption?: string;
  loadingLabel?: string;
  loadLabel?: string;
  retryLabel?: string;
  firstPageRetryLabel?: string;
  firstPageLoadedLabel?: string;
  firstPageEmptyLabel?: string;
  disabled?: boolean;
  children?: ReactNode;
}

export function PageContinuation<T>({
  list,
  focusAfterLastPage,
  feedbackCaption,
  loadingLabel = 'Loading…',
  loadLabel = 'Load more',
  retryLabel = 'Retry loading more',
  firstPageRetryLabel = 'Try again',
  firstPageLoadedLabel = 'List loaded.',
  firstPageEmptyLabel = 'No items found.',
  disabled = false,
  children,
}: Props<T>) {
  const focusedControl = useRef<'first' | 'more' | null>(null);
  const showMore = !list.accessDenied && list.hasMore;
  const showFirstRetry =
    !list.accessDenied && !list.hasMore && (list.error !== null || (list.firstPageRetry && list.loading));
  const finalPage = list.appended !== null && !list.hasMore;
  const filterResult = list.filterResult;
  const filterMessage =
    filterResult == null
      ? ''
      : filterResult.count === 0 && !filterResult.hasMore
        ? 'No matching items.'
        : `${filterResult.count} matching ${filterResult.count === 1 ? 'item' : 'items'} loaded.${filterResult.hasMore ? ' More available.' : ''}`;
  const message = list.loading
    ? loadingLabel
    : list.appended !== null
      ? `${list.appended} more ${list.appended === 1 ? 'item' : 'items'} loaded. ${list.items.length} shown.${finalPage ? ' No more items.' : ''}`
      : list.firstPageRetry && list.error === null
        ? list.items.length > 0 || list.hasMore
          ? firstPageLoadedLabel
          : firstPageEmptyLabel
        : filterMessage;
  const userPaging = showMore || list.firstPageRetry;
  const feedback = feedbackCaption !== undefined && message ? `${feedbackCaption}: ${message}` : '';
  useLayoutEffect(() => {
    const removed =
      focusedControl.current === 'first' ? !showFirstRetry : focusedControl.current === 'more' && !showMore;
    if (!removed) return;
    focusedControl.current = null;
    if (document.activeElement === document.body) {
      focusAfterLastPage();
    }
  }, [focusAfterLastPage, showMore, showFirstRetry]);

  const clearFocus = (event: FocusEvent<HTMLButtonElement>) => {
    if (event.relatedTarget !== null && event.relatedTarget !== document.body) focusedControl.current = null;
  };

  return (
    <>
      <p aria-live="polite" className="list-status">
        {filterMessage ? <span className="visually-hidden">{message}</span> : message}
      </p>
      {feedbackCaption !== undefined && (
        <ModalFeedback>
          <FeedbackRegion results={!list.loading && feedback ? [{ key: 'page', message: feedback }] : []}>
            {list.loading && userPaging && feedback && <p>{feedback}</p>}
          </FeedbackRegion>
        </ModalFeedback>
      )}
      {children}
      {showFirstRetry ? (
        <PendingButton
          type="button"
          onFocus={() => {
            focusedControl.current = 'first';
          }}
          onBlur={clearFocus}
          pending={list.loading}
          pendingLabel="Retrying…"
          aria-disabled={disabled}
          onClick={list.retryFirstPage}
        >
          {firstPageRetryLabel}
        </PendingButton>
      ) : null}
      {showMore ? (
        <button
          type="button"
          onFocus={() => {
            focusedControl.current = 'more';
          }}
          onBlur={clearFocus}
          onClick={() => {
            if (!list.loading && !disabled) list.loadMore();
          }}
          aria-busy={list.loading}
          aria-disabled={list.loading || disabled}
        >
          {list.loading ? 'Loading…' : list.error !== null ? retryLabel : loadLabel}
        </button>
      ) : null}
    </>
  );
}
