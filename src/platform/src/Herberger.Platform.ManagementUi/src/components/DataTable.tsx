import { useRef, type ReactNode } from 'react';
import { useListResultFocus } from './useListResultFocus';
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
  const resultRef = useRef<HTMLParagraphElement>(null);
  const controls = useListResultFocus(list, resultRef);
  if (list.error !== null && list.items.length === 0) {
    return (
      <div className="list-error">
        <p ref={resultRef} tabIndex={-1} role="alert">
          {list.error.message}
        </p>
        <button type="button" onClick={controls.retry}>
          Try again
        </button>
      </div>
    );
  }

  if (!list.loading && list.items.length === 0) {
    return (
      <p ref={resultRef} tabIndex={-1} className="empty">
        {empty}
      </p>
    );
  }

  return (
    <div className="table-wrap" aria-busy={list.loading}>
      <table>
        <caption>{caption}</caption>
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
          {list.items.map((item) => (
            <tr key={rowKey(item)}>
              {columns.map((column) => (
                <td key={column.header}>{column.cell(item)}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      <p ref={list.error === null ? resultRef : undefined} tabIndex={-1} aria-live="polite" className="list-status">
        {list.loading ? 'Loading…' : list.error === null ? `${list.items.length} entries loaded.` : ''}
      </p>
      {list.error !== null ? (
        <div className="list-error">
          <p ref={resultRef} tabIndex={-1} role="alert">
            {list.error.message}
          </p>
          {!list.hasMore && (
            <button type="button" onClick={controls.retry}>
              Try again
            </button>
          )}
        </div>
      ) : null}
      {list.hasMore ? (
        <button type="button" onClick={controls.loadMore} aria-busy={list.loading} aria-disabled={list.loading}>
          {list.loading ? 'Loading…' : list.error === null ? 'Load more' : 'Try loading more again'}
        </button>
      ) : null}
    </div>
  );
}
