import { Component, createRef, type ReactNode } from 'react';
import { Link } from 'react-router';
import { PageContinuation } from './PageContinuation';
import type { PagedList } from './usePagedList';

export interface Column<T> {
  header: string;
  cell: (item: T) => ReactNode;
}

interface DataTableProps<T> {
  caption: string;
  columns: Column<T>[];
  list: PagedList<T>;
  rowKey: (item: T) => string;
  empty: string;
  preserveRowFocus?: boolean;
}

/** An accessible table of one paged list, with "Load more" and an empty state that says what to do. */
export class DataTable<T> extends Component<DataTableProps<T>> {
  private readonly firstNewRow = createRef<HTMLTableRowElement>();
  private readonly tableCaption = createRef<HTMLTableCaptionElement>();
  private readonly body = createRef<HTMLTableSectionElement>();
  private readonly emptyState = createRef<HTMLParagraphElement>();
  private readonly accessNotice = createRef<HTMLParagraphElement>();

  getSnapshotBeforeUpdate(): Element | null {
    const focused = document.activeElement;
    if (!this.props.preserveRowFocus || focused === null) return null;
    return focused === this.tableCaption.current ||
      focused === this.emptyState.current ||
      this.body.current?.contains(focused)
      ? focused
      : null;
  }

  componentDidUpdate(_props: DataTableProps<T>, _state: unknown, focused: Element | null) {
    if (focused !== null && !focused.isConnected && document.activeElement === document.body) {
      (this.tableCaption.current ?? this.emptyState.current ?? this.accessNotice.current)?.focus();
    }
  }

  render() {
    const { caption, columns, list, rowKey, empty } = this.props;
    const finalPage = list.appended !== null && !list.hasMore;
    const firstPageFailed = list.error !== null && !list.hasMore;
    const isEmpty = !list.loading && list.items.length === 0 && !list.hasMore && !finalPage;

    return (
      <div className="table-wrap">
        {firstPageFailed || (list.firstPageRetry && list.loading && !list.hasMore) ? null : isEmpty ? (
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
        <PageContinuation
          list={list}
          focusAfterLastPage={() =>
            (
              this.firstNewRow.current ??
              this.tableCaption.current ??
              this.emptyState.current ??
              this.accessNotice.current
            )?.focus()
          }
        >
          {list.refreshError ? <RefreshError /> : null}
          {list.error !== null &&
            (list.accessDenied ? (
              <p ref={this.accessNotice} role="alert" tabIndex={-1}>
                {list.error.status === 401 ? (
                  <>
                    Your session is no longer valid.{' '}
                    <Link to="/sign-in" reloadDocument>
                      Sign in again
                    </Link>{' '}
                    to view this list.
                  </>
                ) : (
                  <>
                    You don’t have permission to view this list.{' '}
                    {list.error.problem.contact === undefined
                      ? 'Ask one of the club’s administrators if you need access.'
                      : `Ask ${list.error.problem.contact}, one of the club’s administrators, if you need access.`}
                  </>
                )}
              </p>
            ) : (
              <p role="alert">{list.error.message}</p>
            ))}
        </PageContinuation>
      </div>
    );
  }
}

function RefreshError() {
  return <p aria-live="polite">Could not refresh this list. It will be checked again automatically.</p>;
}
