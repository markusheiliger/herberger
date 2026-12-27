import { Component, createRef, type ReactNode } from 'react';
import { AccessDeniedNotice } from './AccessDeniedNotice';
import { FeedbackRegion, ModalFeedback } from './Notices';
import { PageContinuation } from './PageContinuation';
import type { PagedList } from './usePagedList';

export interface Column<T> {
  header: string;
  cell: (item: T) => ReactNode;
}

interface DataTableProps<T> {
  caption: string;
  denialCaption?: string;
  columns: Column<T>[];
  list: PagedList<T>;
  rowKey: (item: T) => string;
  empty: string;
  preserveRowFocus?: boolean;
}

interface DataTableState {
  scrollable: boolean;
}

/** An accessible table of one paged list, with "Load more" and an empty state that says what to do. */
export class DataTable<T> extends Component<DataTableProps<T>, DataTableState> {
  state: DataTableState = { scrollable: false };
  private readonly firstNewRow = createRef<HTMLTableRowElement>();
  private readonly tableRegion = createRef<HTMLDivElement>();
  private regionObserver: ResizeObserver | null = null;
  private observed: Element[] = [];
  private readonly tableCaption = createRef<HTMLTableCaptionElement>();
  private readonly body = createRef<HTMLTableSectionElement>();
  private readonly emptyState = createRef<HTMLParagraphElement>();
  private readonly accessNotice = createRef<HTMLParagraphElement>();

  getSnapshotBeforeUpdate(): Element | null {
    const focused = document.activeElement;
    if ((!this.props.preserveRowFocus && !this.props.list.accessDenied) || focused === null) return null;
    return focused === this.tableRegion.current ||
      focused === this.tableCaption.current ||
      focused === this.emptyState.current ||
      this.body.current?.contains(focused)
      ? focused
      : null;
  }

  componentDidMount() {
    this.observeRegion();
  }

  componentWillUnmount() {
    this.regionObserver?.disconnect();
  }

  componentDidUpdate(_props: DataTableProps<T>, _state: DataTableState, focused: Element | null) {
    this.observeRegion();
    if (focused !== null && !focused.isConnected && document.activeElement === document.body) {
      (
        this.tableCaption.current ??
        this.emptyState.current ??
        this.accessNotice.current ??
        this.tableRegion.current
      )?.focus();
    }
  }

  /** Makes the table region a Tab stop only while it scrolls horizontally, so keyboard users can scroll it. */
  private observeRegion() {
    const region = this.tableRegion.current;
    const targets = [region, region?.querySelector(':scope > table') ?? null].filter((element) => element !== null);
    if (
      typeof ResizeObserver !== 'undefined' &&
      (targets.length !== this.observed.length || targets.some((element, index) => element !== this.observed[index]))
    ) {
      this.regionObserver ??= new ResizeObserver(() => this.measureRegion());
      this.regionObserver.disconnect();
      targets.forEach((element) => this.regionObserver?.observe(element));
      this.observed = targets;
    }
    this.measureRegion();
  }

  private measureRegion() {
    const region = this.tableRegion.current;
    const scrollable = region !== null && region.scrollWidth > region.clientWidth;
    if (scrollable !== this.state.scrollable) this.setState({ scrollable });
  }

  render() {
    const { caption: authorizedCaption, denialCaption = authorizedCaption, columns, list, rowKey, empty } = this.props;
    const caption = list.accessDenied ? denialCaption : authorizedCaption;
    const finalPage = list.appended !== null && !list.hasMore;
    const firstPageFailed = list.error !== null && !list.hasMore;
    const isEmpty = !list.loading && list.items.length === 0 && !list.hasMore;
    const regionTabIndex = this.state.scrollable ? 0 : this.props.preserveRowFocus ? -1 : undefined;
    const refreshFailure = 'Could not refresh this list. It will be checked again automatically.';

    return (
      <div className="table-wrap" role="region" aria-label={caption} tabIndex={regionTabIndex} ref={this.tableRegion}>
        {firstPageFailed || list.firstPageRetry === 'pending' ? null : isEmpty ? (
          <p className="empty" ref={this.emptyState} tabIndex={-1}>
            {empty}
          </p>
        ) : (
          <table>
            <caption ref={this.tableCaption} tabIndex={-1}>
              {caption}
            </caption>
            <thead>
              <tr>
                {columns.map((column) => (
                  <th key={column.header} scope="col">
                    {column.header}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody ref={this.body}>
              {list.items.map((item, index) => {
                const firstOnFinalPage =
                  finalPage && list.appended !== null && index === list.items.length - list.appended;
                return (
                  <tr
                    key={rowKey(item)}
                    ref={firstOnFinalPage ? this.firstNewRow : undefined}
                    tabIndex={firstOnFinalPage ? -1 : undefined}
                  >
                    {columns.map((column) => (
                      <td key={column.header}>{column.cell(item)}</td>
                    ))}
                  </tr>
                );
              })}
            </tbody>
          </table>
        )}
        <ModalFeedback>
          <FeedbackRegion
            error
            results={
              list.error !== null && !list.accessDenied
                ? [{ key: 'list-error', message: `${caption}: ${list.error.message}`, occurrence: list.error }]
                : []
            }
          />
          <FeedbackRegion
            error
            showRetained
            results={list.refreshError ? [{ key: 'refresh', message: `${caption}: ${refreshFailure}` }] : []}
          />
        </ModalFeedback>
        <PageContinuation
          list={list}
          feedbackCaption={caption}
          focusAfterLastPage={() =>
            (
              this.firstNewRow.current ??
              this.tableCaption.current ??
              this.emptyState.current ??
              this.accessNotice.current
            )?.focus()
          }
        >
          <div aria-live="assertive">{list.refreshError && <p>{refreshFailure}</p>}</div>
          {list.error !== null &&
            (list.accessDenied ? (
              <AccessDeniedNotice ref={this.accessNotice} error={list.error} resource="this list" />
            ) : (
              <p role="alert">{list.error.message}</p>
            ))}
        </PageContinuation>
      </div>
    );
  }
}
