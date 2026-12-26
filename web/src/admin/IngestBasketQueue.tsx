import { useState } from 'react';
import { Badge, Button, ErrorText, Muted } from '@ui';
import {
  cancelIngestQueueItem,
  clearIngestQueue,
  enqueueIngestBasket,
  moveIngestQueueItem,
  pauseIngestQueue,
  resumeIngestQueue,
  type IngestBasketItemInput,
  type IngestQueueItem,
  type IngestQueueSnapshot,
  type IngestSourceEntry,
} from './ingestControlApi';
import styles from './Admin.module.css';

interface IngestBasketQueueProps {
  tenant: string;
  cliAvailable: boolean;
  basket: IngestBasketItemInput[];
  canonicalOrder: boolean;
  onCanonicalOrderChange: (value: boolean) => void;
  onMoveBasket: (index: number, delta: -1 | 1) => void;
  onRemoveBasket: (index: number) => void;
  onClearBasket: () => void;
  onBasketQueued: (note: string) => Promise<void>;
  queue: IngestQueueSnapshot | undefined;
  entryByName: Map<string, IngestSourceEntry>;
  formatSource: (name: string) => string;
  onQueueChanged: () => Promise<void>;
}

export function IngestBasketQueue({
  tenant,
  cliAvailable,
  basket,
  canonicalOrder,
  onCanonicalOrderChange,
  onMoveBasket,
  onRemoveBasket,
  onClearBasket,
  onBasketQueued,
  queue,
  entryByName,
  formatSource,
  onQueueChanged,
}: IngestBasketQueueProps) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const pending = queue?.pending ?? [];
  const recent = queue?.recent ?? [];
  const active = queue?.active ?? null;
  const paused = queue?.paused ?? false;

  async function submitBasket() {
    if (basket.length === 0 || busy) return;
    setBusy('submit-basket');
    setError(null);
    try {
      const res = await enqueueIngestBasket(
        { items: basket, canonical_order: canonicalOrder, allow_duplicate: false },
        { tenant },
      );
      onClearBasket();
      await onBasketQueued(res.note);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setBusy(null);
    }
  }

  async function togglePause() {
    if (busy) return;
    setBusy('pause');
    setError(null);
    try {
      if (paused) await resumeIngestQueue({ tenant });
      else await pauseIngestQueue({ tenant });
      await onQueueChanged();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setBusy(null);
    }
  }

  async function moveItem(item: IngestQueueItem, direction: 'up' | 'down' | 'top' | 'bottom') {
    if (busy) return;
    setBusy(`move:${item.queue_id}`);
    setError(null);
    try {
      await moveIngestQueueItem(item.queue_id, direction, { tenant });
      await onQueueChanged();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setBusy(null);
    }
  }

  async function cancelItem(item: IngestQueueItem) {
    if (busy) return;
    setBusy(`cancel:${item.queue_id}`);
    setError(null);
    try {
      await cancelIngestQueueItem(item.queue_id, { tenant });
      await onQueueChanged();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setBusy(null);
    }
  }

  async function clearScope(scope: 'pending' | 'finished') {
    if (busy) return;
    setBusy(`clear:${scope}`);
    setError(null);
    try {
      await clearIngestQueue(scope, { tenant });
      await onQueueChanged();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setBusy(null);
    }
  }

  async function requeueItem(item: IngestQueueItem) {
    if (busy) return;
    setBusy(`requeue:${item.queue_id}`);
    setError(null);
    try {
      const kind = item.item_kind === 'category' ? 'category' : 'source';
      await enqueueIngestBasket(
        {
          items: [{
            kind,
            source: item.source,
            ...(item.path ? { path: item.path } : {}),
            ...(item.arguments.length ? { arguments: item.arguments } : {}),
          }],
          canonical_order: false,
          allow_duplicate: false,
        },
        { tenant },
      );
      await onQueueChanged();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setBusy(null);
    }
  }

  return (
    <>
      {basket.length > 0 && (
        <section className={styles.basketCard} aria-label="Ingest basket">
          <div className={styles.processHeader}>
            <div className={styles.categoryBadges}>
              <strong>{`Ingest basket (${basket.length})`}</strong>
              <Badge>sequential</Badge>
            </div>
            <div className={styles.categoryActions}>
              <label className={styles.basketCheckbox}>
                <input
                  type="checkbox"
                  checked={canonicalOrder}
                  onChange={(e) => onCanonicalOrderChange(e.target.checked)}
                />
                <span>Sort by recipe dependency order</span>
              </label>
              <Button variant="ghost" disabled={busy !== null} onClick={onClearBasket}>
                Clear basket
              </Button>
              <Button
                loading={busy === 'submit-basket'}
                disabled={busy !== null || !cliAvailable}
                onClick={() => void submitBasket()}
              >
                {`Queue basket (${basket.length})`}
              </Button>
            </div>
          </div>
          <Muted>Items run strictly one at a time in the server queue so PostgreSQL connection pools are never exhausted.</Muted>
          <ol className={styles.queueList}>
            {basket.map((item, idx) => {
              const entry = item.kind !== 'category' ? entryByName.get(item.source) : undefined;
              return (
                <li key={`${item.kind ?? 'source'}:${item.source}:${item.path ?? ''}:${idx}`} className={styles.queueRow}>
                  <div className={styles.queueRowMain}>
                    <span className={styles.sourceChipNum}>{`${idx + 1}.`}</span>
                    <strong>{formatSource(item.source)}</strong>
                    {item.kind === 'category' && <Badge>category</Badge>}
                    {entry?.registration_count != null && <Badge>admitted</Badge>}
                    {entry && entry.registration_count == null && <Badge>{entry.stage_status}</Badge>}
                    {item.path && <code>{item.path}</code>}
                    {entry && entry.after.length > 0 && <Muted>{`after: ${entry.after.join(', ')}`}</Muted>}
                  </div>
                  <div className={styles.queueActions}>
                    <Button variant="ghost" disabled={idx === 0 || busy !== null} onClick={() => onMoveBasket(idx, -1)}>↑</Button>
                    <Button variant="ghost" disabled={idx === basket.length - 1 || busy !== null} onClick={() => onMoveBasket(idx, 1)}>↓</Button>
                    <Button variant="ghost" disabled={busy !== null} onClick={() => onRemoveBasket(idx)}>Remove</Button>
                  </div>
                </li>
              );
            })}
          </ol>
        </section>
      )}

      {(active !== null || pending.length > 0 || recent.length > 0 || paused) && (
        <section className={styles.processReceipt} aria-label="Sequential ingest queue">
          <div className={styles.processHeader}>
            <div className={styles.categoryBadges}>
              <strong>Sequential run queue</strong>
              <Badge>{paused ? 'paused' : active ? 'running' : pending.length > 0 ? 'ready' : 'idle'}</Badge>
              {pending.length > 0 && <Badge>{`${pending.length} queued`}</Badge>}
            </div>
            <div className={styles.categoryActions}>
              <Button variant="ghost" loading={busy === 'pause'} disabled={busy !== null} onClick={() => void togglePause()}>
                {paused ? 'Resume queue' : 'Pause queue'}
              </Button>
              {pending.length > 0 && (
                <Button variant="ghost" loading={busy === 'clear:pending'} disabled={busy !== null} onClick={() => void clearScope('pending')}>
                  {`Cancel queued (${pending.length})`}
                </Button>
              )}
              {recent.length > 0 && (
                <Button variant="ghost" loading={busy === 'clear:finished'} disabled={busy !== null} onClick={() => void clearScope('finished')}>
                  Clear finished
                </Button>
              )}
            </div>
          </div>
          {paused && (
            <Muted>Queue is paused — the active job (if any) will finish normally, and waiting items will not launch until resumed.</Muted>
          )}
          {active && (
            <div className={styles.queueRow}>
              <div className={styles.queueRowMain}>
                <Badge>running</Badge>
                <strong>{formatSource(active.source)}</strong>
                {active.pid != null && <Muted>{`PID ${active.pid}`}</Muted>}
                {active.path && <code>{active.path}</code>}
              </div>
            </div>
          )}
          {pending.length > 0 && (
            <ol className={styles.queueList}>
              {pending.map((item, idx) => (
                <li key={item.queue_id} className={styles.queueRow}>
                  <div className={styles.queueRowMain}>
                    <span className={styles.sourceChipNum}>{`#${idx + 1}`}</span>
                    <strong>{formatSource(item.source)}</strong>
                    <Badge>{item.item_kind}</Badge>
                    {item.path && <code>{item.path}</code>}
                  </div>
                  <div className={styles.queueActions}>
                    <Button variant="ghost" disabled={idx === 0 || busy !== null} onClick={() => void moveItem(item, 'top')}>Top</Button>
                    <Button variant="ghost" disabled={idx === 0 || busy !== null} onClick={() => void moveItem(item, 'up')}>↑</Button>
                    <Button variant="ghost" disabled={idx === pending.length - 1 || busy !== null} onClick={() => void moveItem(item, 'down')}>↓</Button>
                    <Button variant="ghost" loading={busy === `cancel:${item.queue_id}`} disabled={busy !== null} onClick={() => void cancelItem(item)}>
                      Remove
                    </Button>
                  </div>
                </li>
              ))}
            </ol>
          )}
          {recent.length > 0 && (
            <details>
              <summary>{`Recent queue history (${recent.length})`}</summary>
              <ul className={styles.queueList}>
                {recent.slice(0, 10).map((item) => (
                  <li key={item.queue_id} className={styles.queueRow}>
                    <div className={styles.queueRowMain}>
                      <Badge>{item.status}</Badge>
                      <strong>{formatSource(item.source)}</strong>
                      {item.exit_code != null && item.exit_code !== 0 && <Muted>{`exit ${item.exit_code}`}</Muted>}
                      {item.error && <span className={styles.runErr}>{item.error}</span>}
                    </div>
                    {(item.status === 'failed' || item.status === 'cancelled') && (item.item_kind === 'source' || item.item_kind === 'category') && (
                      <div className={styles.queueActions}>
                        <Button variant="ghost" loading={busy === `requeue:${item.queue_id}`} disabled={busy !== null || !cliAvailable} onClick={() => void requeueItem(item)}>
                          Re-queue
                        </Button>
                      </div>
                    )}
                  </li>
                ))}
              </ul>
            </details>
          )}
        </section>
      )}
      {error && <ErrorText role="alert">{error}</ErrorText>}
    </>
  );
}
