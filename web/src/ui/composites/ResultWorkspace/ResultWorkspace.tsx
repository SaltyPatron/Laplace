import { useDeferredValue, useEffect, useId, useMemo, useRef, useState, type ReactNode } from 'react';
import { Button } from '../../primitives/Button';
import {
  orderIndices, type RowOrder,
  rowFields,
  rowValue,
  valueText,
  receivedRow,
  selectReceivedRows,
  receivedRowsExport,
  type RowSnapshot,
  type SelectedRow,
} from '../../lib/resultRows';
import styles from './ResultWorkspace.module.css';
import { CellValue, SelectedComparison } from './ResultWorkspaceParts';

export interface ResultColumn<T extends object> {
  key: string;
  label: string;
  /** Display/navigation only. Values and exports always come from the received row. */
  render?: (row: T) => ReactNode;
  /** Optional read-only detail link/realization; table actions are never replayed here. */
  detail?: (row: T) => ReactNode;
}

export interface ResultWorkspaceProps<T extends object> {
  /** Changing principal/tenant/collection scope disposes all retained selections. */
  scopeKey: string;
  label: string;
  snapshot: RowSnapshot<T>;
  columns?: readonly ResultColumn<T>[];
  rowLabel?: (row: T, index: number) => string;
  /** Stable presentation key for an explicitly identified row, not selection identity. */
  rowKey?: (row: T, index: number) => string;
  filterText?: string;
  onFilterTextChange?: (text: string) => void;
  /** Receipt tables can opt out of working-set selection controls. */
  selectable?: boolean;
  /** Compress explanatory chrome without changing the received-row boundary or export semantics. */
  compact?: boolean;
}

export function ResultWorkspace<T extends object>(props: ResultWorkspaceProps<T>) {
  return <ReceivedWorkspace key={props.scopeKey} {...props} />;
}

function ReceivedWorkspace<T extends object>({
  label,
  snapshot,
  columns,
  rowLabel,
  rowKey,
  filterText,
  onFilterTextChange,
  selectable = true,
  compact = false,
}: ResultWorkspaceProps<T>) {
  const id = useId();
  const [pageState, setPageState] = useState(0);
  const [pageSize, setPageSize] = useState(25);
  const [visibility, setVisibility] = useState<Record<string, boolean>>({});
  const [columnQuery, setColumnQuery] = useState('');
  const [localFilter, setLocalFilter] = useState('');
  const filter = filterText ?? localFilter;
  const deferredFilter = useDeferredValue(filter);
  const [selected, setSelected] = useState<SelectedRow<T>[]>([]);
  const [inspected, setInspected] = useState<SelectedRow<T> | null>(null);
  const [compare, setCompare] = useState(false);
  const [comparePage, setComparePage] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const pageCheckbox = useRef<HTMLInputElement>(null);
  const inspectHeading = useRef<HTMLHeadingElement>(null);
  const opener = useRef<HTMLButtonElement | null>(null);

  const fields = useMemo<ResultColumn<T>[]>(() => {
    const declared = columns ?? [];
    const named = new Set(declared.map((column) => column.key));
    return [
      ...declared,
      ...rowFields(snapshot.rows)
        .filter((key) => !named.has(key))
        .map((key) => ({ key, label: key })),
    ];
  }, [columns, snapshot.rows]);

  const isVisible = (key: string) =>
    visibility[key] ?? (!columns || columns.some((column) => column.key === key));
  const columnNeedle = columnQuery.trim().toLocaleLowerCase();
  const columnMatches = fields.filter(({ key, label }) =>
    !columnNeedle || [key, label].some(value => value.toLocaleLowerCase().includes(columnNeedle)));
  const visible = fields.filter((field) => isVisible(field.key));
  const [order, setOrder] = useState<RowOrder | null>(null);
  const filtered = useMemo(
    () => snapshot.rows.flatMap((row, index) =>
      !deferredFilter || Object.keys(row).some((key) => valueText(rowValue(row, key)).includes(deferredFilter))
        ? [index]
        : []),
    [snapshot.rows, deferredFilter],
  );
  const matching = useMemo(() => orderIndices(snapshot.rows, filtered, order), [snapshot.rows, filtered, order]);
  const pageCount = Math.max(1, Math.ceil(matching.length / pageSize));
  const page = Math.min(pageState, pageCount - 1);
  const start = page * pageSize;
  const indices = matching.slice(start, start + pageSize);
  const keys = new Set(selected.map((entry) => entry.key));
  const checked = selectable
    ? indices.filter((index) => keys.has(receivedRow(snapshot, index).key)).length
    : 0;
  const previous = selectable
    ? selected.filter((entry) => entry.snapshot.id !== snapshot.id).length
    : 0;

  useEffect(() => {
    if (!selectable || !pageCheckbox.current) return;
    pageCheckbox.current.indeterminate = checked > 0 && checked < indices.length;
  }, [selectable, checked, indices.length]);

  useEffect(() => {
    if (inspected) inspectHeading.current?.focus();
  }, [inspected]);

  const nameOf = (entry: SelectedRow<T>) =>
    rowLabel?.(entry.row, entry.index) || `Returned row ${entry.index + 1}`;

  function toggle(indicesToSelect: number[], checkedValue: boolean) {
    if (!selectable) return;
    setSelected((current) => selectReceivedRows(current, snapshot, indicesToSelect, checkedValue));
  }

  function download(entries: SelectedRow<T>[], subset: 'page' | 'response' | 'selection') {
    let url: string | undefined;
    try {
      const body = receivedRowsExport(entries, subset, subset === 'page'
        ? {page: page + 1, page_size: pageSize, matching: matching.length, order} : undefined);
      url = URL.createObjectURL(new Blob([body], { type: 'application/json;charset=utf-8' }));
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = `laplace-${subset}-rows.json`;
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      setError(null);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      if (url) {
        const objectUrl = url;
        setTimeout(() => URL.revokeObjectURL(objectUrl), 1000);
      }
    }
  }

  async function copyEntry(entry: SelectedRow<T>) {
    try {
      if (!navigator.clipboard?.writeText) {
        throw new Error('Clipboard is unavailable here. Select the displayed value to copy it, or export JSON.');
      }
      await navigator.clipboard.writeText(receivedRowsExport([entry], 'row'));
      setError(null);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    }
  }

  const tableChromeColumns = visible.length + 1 + (selectable ? 1 : 0);

  return (
    <section aria-label={label} className={styles.workspace}>
      <p className={styles.boundary}>{snapshot.boundary}</p>
      <p className={styles.meta}>
        Received <time dateTime={snapshot.receivedAt}>{new Date(snapshot.receivedAt).toLocaleString()}</time>.
        {order ? <> Sorted by {fields.find(field => field.key === order.key)?.label ?? order.key} ({order.direction}).
          <Button variant="ghost" onClick={() => { setOrder(null); setPageState(0); }}>Restore server order</Button></>
          : ' Server order.'} Sorting and filtering apply to received rows only.
      </p>

      <div className={styles.toolbar}>
        <label htmlFor={`${id}-find`}>{compact ? 'Find' : 'Find within received rows'}</label>
        <input
          id={`${id}-find`}
          type="search"
          value={filter}
          aria-describedby={compact ? undefined : `${id}-find-help`}
          onChange={(event) => {
            setLocalFilter(event.target.value);
            onFilterTextChange?.(event.target.value);
            setPageState(0);
          }}
        />
        {!compact && (
          <span id={`${id}-find-help`} className={styles.meta}>
            Case-sensitive; searches this response only.
          </span>
        )}
        <label htmlFor={`${id}-page-size`}>{compact ? 'Rows' : 'Rows per presentation page'}</label>
        <select
          id={`${id}-page-size`}
          value={pageSize}
          onChange={(event) => {
            setPageSize(Number(event.target.value));
            setPageState(0);
          }}
        >
          {[25, 50, 100, 200].map((size) => <option key={size} value={size}>{size}</option>)}
        </select>
        <details className={styles.columns}
          onKeyDown={event => {
            if (event.key !== 'Escape' || !event.currentTarget.open) return;
            event.preventDefault();
            event.stopPropagation();
            event.currentTarget.open = false;
            event.currentTarget.querySelector('summary')?.focus();
          }}>
          <summary>Columns ({visible.length}/{fields.length})</summary>
          <div className={styles.columnTools}>
            <input type="search" aria-label="Find columns" placeholder="Find by label or field" value={columnQuery}
              onChange={event => setColumnQuery(event.target.value)} />
            <Button variant="ghost" size="sm" onClick={() => { setVisibility({}); setColumnQuery(''); }}>Restore defaults</Button>
            <span role="status">{columnMatches.length} matching · {visible.length} shown</span>
          </div>
          <div className={styles.columnOptions}>
            {columnMatches.map(field => (
              <label key={field.key}>
                <input type="checkbox" checked={isVisible(field.key)}
                  onChange={event => {
                    const checked = event.currentTarget.checked;
                    setVisibility(current => ({ ...current, [field.key]: checked }));
                  }} />
                <span>{field.label}{field.label !== field.key && <small>{field.key}</small>}</span>
              </label>
            ))}
          </div>
        </details>
        <Button
          variant="ghost"
          disabled={snapshot.rows.length === 0}
          onClick={() => download(snapshot.rows.map((_, index) => receivedRow(snapshot, index)), 'response')}
        >
          Export received response
        </Button>
        <Button variant="ghost" disabled={!indices.length || deferredFilter !== filter}
          onClick={() => download(indices.map(index => receivedRow(snapshot, index)), 'page')}>
          Export this page ({indices.length})
        </Button>
      </div>

      {selectable && (
        <div className={styles.toolbar} aria-label="Working selection">
          <span role="status">
            {selected.length} selected{previous > 0 ? ` · ${previous} retained from earlier responses` : ''}
          </span>
          <Button variant="ghost" disabled={selected.length === 0} onClick={() => { setSelected([]); setCompare(false); }}>
            Clear selection
          </Button>
          <Button
            variant="ghost"
            disabled={selected.length < 2}
            onClick={() => { setCompare(!compare); setComparePage(0); }}
          >
            {compare ? 'Hide comparison' : 'Compare selected fields'}
          </Button>
          <Button variant="ghost" disabled={selected.length === 0} onClick={() => download(selected, 'selection')}>
            Export selected rows
          </Button>
        </div>
      )}

      {error && <p className={styles.error} role="alert">{error}</p>}

      {snapshot.rows.length === 0 ? (
        <p>No rows were returned in this response.</p>
      ) : (
        <>
          <div className={styles.scroll} role="region" aria-label={`${label} table`} tabIndex={0}>
            <table className={styles.table}>
              <caption>
                {label} — rows {matching.length === 0 ? 0 : start + 1}–{Math.min(start + pageSize, matching.length)} of {matching.length} matching in {snapshot.rows.length} received
              </caption>
              <thead>
                <tr>
                  {selectable && (
                    <th scope="col">
                      <input
                        ref={pageCheckbox}
                        type="checkbox"
                        aria-label="Select only this presentation page"
                        checked={checked === indices.length && indices.length > 0}
                        onChange={(event) => toggle(indices, event.target.checked)}
                      />
                    </th>
                  )}
                  <th scope="col">Inspect</th>
                  {visible.map((field) => {
                    const active = order?.key === field.key ? order.direction : undefined;
                    return <th key={field.key} scope="col" aria-sort={active}>
                      <button type="button" className={styles.sort} aria-label={`Sort by ${field.label}`}
                        onClick={() => {
                          setOrder(active === 'descending' ? null : { key: field.key, direction: active ? 'descending' : 'ascending' });
                          setPageState(0);
                        }}>
                        {field.label} <span aria-hidden="true">{active === 'ascending' ? '↑' : active ? '↓' : '↕'}</span>
                      </button>
                    </th>;
                  })}
                </tr>
              </thead>
              <tbody>
                {matching.length === 0 && (
                  <tr><td colSpan={tableChromeColumns}>No received rows match this filter. Clear the filter to see the response.</td></tr>
                )}
                {indices.map((index) => {
                  const entry = receivedRow(snapshot, index);
                  const selectedRow = selectable && keys.has(entry.key);
                  return (
                    <tr key={rowKey?.(entry.row, index) ?? entry.key} data-selected={selectedRow || undefined}>
                      {selectable && (
                        <td>
                          <input
                            type="checkbox"
                            aria-label={`Select ${nameOf(entry)}`}
                            checked={keys.has(entry.key)}
                            onChange={(event) => toggle([index], event.target.checked)}
                          />
                        </td>
                      )}
                      <td>
                        <Button
                          variant="ghost"
                          aria-label={`Inspect ${nameOf(entry)}`}
                          aria-expanded={inspected?.key === entry.key}
                          aria-controls={`${id}-inspector`}
                          onClick={(event) => {
                            opener.current = event.currentTarget;
                            setInspected(entry);
                          }}
                        >
                          Open
                        </Button>
                      </td>
                      {visible.map((field) => (
                        <td key={field.key}>
                          {field.render ? field.render(entry.row) : <CellValue value={rowValue(entry.row, field.key)} />}
                        </td>
                      ))}
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          <div className={styles.toolbar} aria-label="Response presentation pages">
            <Button variant="ghost" disabled={page === 0} onClick={() => setPageState(page - 1)}>Previous rows</Button>
            <span>Page {page + 1} of {pageCount}</span>
            <Button variant="ghost" disabled={page + 1 === pageCount} onClick={() => setPageState(page + 1)}>Next rows</Button>
          </div>
        </>
      )}

      <section onKeyDown={event => {
        if (event.key !== 'Escape' || event.defaultPrevented || !inspected) return;
        event.stopPropagation();
        event.preventDefault();
        setInspected(null);
        if (opener.current?.isConnected) opener.current.focus();
        else document.getElementById(id + '-find')?.focus();
      }} id={`${id}-inspector`} className={styles.inspector} hidden={!inspected} aria-label="Received row detail">
        {inspected && (
          <>
            <div className={styles.toolbar}>
              <h4 ref={inspectHeading} tabIndex={-1}>{nameOf(inspected)}</h4>
              <Button
                variant="ghost"
                onClick={() => {
                  setInspected(null);
                  if (opener.current?.isConnected) opener.current.focus();
                }}
              >
                Close detail
              </Button>
              <Button variant="ghost" onClick={() => void copyEntry(inspected)}>Copy row JSON</Button>
            </div>
            <p className={styles.meta}>
              {inspected.snapshot.id !== snapshot.id ? 'Retained from an earlier response. ' : ''}
              Response ordinal {inspected.index + 1}. {inspected.snapshot.boundary} Received {new Date(inspected.snapshot.receivedAt).toLocaleString()}.
            </p>
            <dl className={styles.values}>
              {Object.keys(inspected.row).map((key) => (
                <div key={key}>
                  <dt>{fields.find((field) => field.key === key)?.label ?? key}</dt>
                  <dd>
                    {fields.find((field) => field.key === key)?.detail?.(inspected.row)}
                    <pre>{valueText(rowValue(inspected.row, key))}</pre>
                  </dd>
                </div>
              ))}
            </dl>
          </>
        )}
      </section>

      {selectable && compare && selected.length > 1 && (
        <SelectedComparison selected={selected} comparePage={comparePage} setComparePage={setComparePage} nameOf={nameOf} />
      )}
    </section>
  );
}
