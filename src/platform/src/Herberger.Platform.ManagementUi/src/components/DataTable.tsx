import type { ReactNode } from 'react';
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
  if (list.error !== null && list.items.length === 0) {
    return (
      <div className="list-error">
        <p role="alert">{list.error.message}</p>
        <button type="button" onClick={list.retry}>
          Try again
        </button>
      </div>
    );
  }

  if (!list.loading && list.items.length === 0) {
    return <p className="empty">{empty}</p>;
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
      <p aria-live="polite" className="list-status">
        {list.loading ? 'Loading…' : list.error === null ? `${list.items.length} entries loaded.` : ''}
      </p>
      {list.error !== null ? (
        <div className="list-error">
          <p role="alert">{list.error.message}</p>
          {!list.hasMore && (
            <button type="button" onClick={list.retry}>
              Try again
            </button>
          )}
        </div>
      ) : null}
      {list.hasMore ? (
        <button type="button" onClick={list.loadMore} aria-busy={list.loading} aria-disabled={list.loading}>
          {list.loading ? 'Loading…' : list.error === null ? 'Load more' : 'Try loading more again'}
        </button>
      ) : null}
    </div>
  );
}
