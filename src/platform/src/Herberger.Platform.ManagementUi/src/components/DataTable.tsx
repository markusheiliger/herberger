import { useRef, type ReactNode } from 'react';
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
}

/** An accessible table of one paged list, with "Load more" and an empty state that says what to do. */
export function DataTable<T>({ caption, columns, list, rowKey, empty }: DataTableProps<T>) {
  const firstNewRow = useRef<HTMLTableRowElement>(null);
  const tableCaption = useRef<HTMLTableCaptionElement>(null);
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
        <p className="empty" tabIndex={-1}>
          {empty}
        </p>
        {list.refreshError ? <RefreshError /> : null}
      </>
    );
  }

  return (
    <div className="table-wrap">
      <table>
        <caption ref={tableCaption} tabIndex={-1}>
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
        <tbody>
          {list.items.map((item, index) => {
            const firstOnFinalPage = finalPage && list.appended !== null && index === list.items.length - list.appended;
            return (
              <tr
                key={rowKey(item)}
                ref={firstOnFinalPage ? firstNewRow : undefined}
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
      <PageContinuation list={list} focusAfterLastPage={() => (firstNewRow.current ?? tableCaption.current)?.focus()}>
        {list.refreshError ? <RefreshError /> : null}
        {list.error !== null ? <p role="alert">{list.error.message}</p> : null}
      </PageContinuation>
    </div>
  );
}

function RefreshError() {
  return <p aria-live="polite">Could not refresh this list. It will be checked again automatically.</p>;
}
