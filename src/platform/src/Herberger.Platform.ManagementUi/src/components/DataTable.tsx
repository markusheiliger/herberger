import { Component, createRef, type ReactNode } from 'react';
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

  getSnapshotBeforeUpdate(): Element | null {
    const focused = document.activeElement;
    return this.props.preserveRowFocus && this.body.current?.contains(focused) ? focused : null;
  }

  componentDidUpdate(_props: DataTableProps<T>, _state: unknown, focused: Element | null) {
    if (focused !== null && !focused.isConnected && document.activeElement === document.body) {
      (this.tableCaption.current ?? this.emptyState.current)?.focus();
    }
  }

  render() {
    const { caption, columns, list, rowKey, empty } = this.props;
    const finalPage = list.appended !== null && !list.hasMore;

    if (list.error !== null && !list.hasMore) {
      return (
        <div className="list-error">
          <p role="alert">{list.error.message}</p>
          <button type="button" onClick={list.reload}>
            Try again
          </button>
        </div>
      );
    }

    if (!list.loading && list.items.length === 0 && !list.hasMore && !finalPage) {
      return (
        <>
          <p className="empty" ref={this.emptyState} tabIndex={-1}>
            {empty}
          </p>
          {list.refreshError ? <RefreshError /> : null}
        </>
      );
    }

    return (
      <div className="table-wrap">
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
        <PageContinuation
          list={list}
          focusAfterLastPage={() => (this.firstNewRow.current ?? this.tableCaption.current)?.focus()}
        >
          {list.refreshError ? <RefreshError /> : null}
          {list.error !== null ? <p role="alert">{list.error.message}</p> : null}
        </PageContinuation>
      </div>
    );
  }
}

function RefreshError() {
  return <p aria-live="polite">Could not refresh this list. It will be checked again automatically.</p>;
}
