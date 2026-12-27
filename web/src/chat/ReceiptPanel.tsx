import { useEffect, useMemo, useRef, useState } from 'react';
import { Link as RouterLink } from 'react-router-dom';
import {
  Button,
  IconButton,
  LookupRow,
  Muted,
  Tooltip,
  TooltipContent,
  TooltipTrigger,
  UnstyledButton,
} from '@ui';
import { apiGet, ApiError, type EvidenceResponse } from '../api/client';
import { useAppStore } from '../store';
import { EntityLink } from '../explore/components/EntityLink';
import evidenceStyles from '../explore/components/EvidenceTable.module.css';
import styles from './ReceiptPanel.module.css';

const WIDTH_KEY = 'laplace.receiptPanelWidth';
const MIN_WIDTH = 280;
const DEFAULT_WIDTH = 340;

function formatMu(value: string | number | null | undefined): string | null {
  if (value === null || value === undefined) return null;
  const n = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(n) ? n.toFixed(1) : null;
}

function readWidth(): number {
  const saved = localStorage.getItem(WIDTH_KEY);
  if (!saved) return DEFAULT_WIDTH;
  const n = parseInt(saved, 10);
  return Number.isFinite(n) ? Math.max(MIN_WIDTH, n) : DEFAULT_WIDTH;
}

function splitSources(label: string): string[] {
  return label.split(',').map((s) => s.trim()).filter(Boolean);
}

const PAGE = 40;

export function ReceiptPanel() {
  const tenant = useAppStore((s) => s.tenant);
  const [target, setTarget] = useState('');
  const [evidence, setEvidence] = useState<EvidenceResponse | null>(null);
  const [error, setError] = useState('');
  const [hasMore, setHasMore] = useState(false);
  const [copied,setCopied] = useState('');
  const hide = useRef<HTMLButtonElement>(null);
  const reopen = useRef<HTMLButtonElement>(null);
  const focusToggle = useRef(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);
  async function copyText(value: string) {
    try {
      await navigator.clipboard.writeText(value);
      setCopied('Copied ' + value);
    } catch {
      setCopied('Copy unavailable. Select this ID to copy it manually · ' + value);
    }
  }
  const [loading, setLoading] = useState(false);
  const [width, setWidth] = useState(readWidth);
  const [collapsed, setCollapsed] = useState(false);
  const widthRef = useRef(width);
  widthRef.current = width;
  useEffect(() => {
    if (focusToggle.current) (collapsed ? reopen : hide).current?.focus();
    focusToggle.current = false;
  }, [collapsed]);

  const grouped = useMemo(() => {
    if (!evidence) return [];
    const map = new Map<string, EvidenceResponse['evidence']>();
    for (const item of evidence.evidence) {
      const key = item.type_id || item.type_label || 'claim';
      const bucket = map.get(key);
      if (bucket) bucket.push(item);
      else map.set(key, [item]);
    }
    return [...map.entries()].sort((a, b) => b[1].length - a[1].length);
  }, [evidence]);

  async function lookup(more = false) {
    const query = more ? evidence?.entity_id : target.trim();
    if (!query || loading) return;
    const limit = more ? (evidence?.evidence.length ?? 0) + PAGE : PAGE;
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    setLoading(true);
    setCopied('');
    setError('');
    if (!more) { setEvidence(null); setHasMore(false); }
    try {
      // The endpoint supports a ranked prefix. Replace it atomically, never
      // concatenate overlapping reads or count a repeated source as a claim.
      const result = await apiGet<EvidenceResponse>(
        `/v1/evidence/${encodeURIComponent(query)}?limit=${limit+1}`, {tenant,signal:controller.signal});
      if (controller.signal.aborted) return;
      if (more && result.entity_id !== evidence?.entity_id) throw new Error('The evidence subject changed.');
      setHasMore(result.evidence.length > limit);
      setEvidence({...result, evidence:result.evidence.slice(0,limit)});
    } catch (e) {
      if (!controller.signal.aborted) setError((more ? 'Previous claims retained. ' : '') +
        (e instanceof ApiError || e instanceof Error ? e.message : 'Evidence lookup failed.'));
    } finally {
      if (!controller.signal.aborted) setLoading(false);
    }
  }

  function onResizeStart(e: React.MouseEvent) {
    e.preventDefault();
    const startX = e.clientX;
    const startW = widthRef.current;
    const maxW = Math.floor(window.innerWidth * 0.6);

    function onMove(ev: MouseEvent) {
      setWidth(Math.max(MIN_WIDTH, Math.min(maxW, startW + (startX - ev.clientX))));
    }
    function onUp() {
      localStorage.setItem(WIDTH_KEY, String(widthRef.current));
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      delete document.body.dataset.receiptResizing;
    }
    document.body.dataset.receiptResizing = 'true';
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  }

  if (collapsed) {
    return (
      <aside className={styles.collapsed} aria-label="Evidence panel collapsed">
        <UnstyledButton type="button" ref={reopen} className={styles.reopen} onClick={() => {focusToggle.current=true;setCollapsed(false);}}>
          Evidence
        </UnstyledButton>
      </aside>
    );
  }

  return (
    <aside aria-label="Evidence" className={styles.panel} style={{ width }}>
      <div
        className={styles.resizeHandle}
        role="separator"
        aria-orientation="vertical"
        aria-label="Resize evidence panel"
        onMouseDown={onResizeStart}
      />
      <div className={styles.body}>
        <div className={styles.heading}>
          <h2>Evidence</h2>
          <Button ref={hide} variant="ghost" size="sm" onClick={() => {focusToggle.current=true;setCollapsed(true);}}>Hide</Button>
        </div>
        <Muted>Grouped provenance receipts — open objects in Explore or copy a stable reference.</Muted>
        <LookupRow
          value={target}
          onChange={setTarget}
          onSubmit={() => void lookup()}
          placeholder="word or entity id"
          submitLabel={loading ? '…' : 'Look up'}
          disabled={loading}
          error={error || null}
        />

        {copied && <div role="status" className={styles.feedback}>{copied}</div>}
        {evidence && (
          <div className={evidenceStyles.evidence}>
            <header className={evidenceStyles.header}>
              <div>
                <h3><EntityLink idHex={evidence.entity_id} label={evidence.entity_label} /></h3>
                <Tooltip>
                  <TooltipTrigger asChild>
                    <code className={evidenceStyles.entityId}>{evidence.entity_id}</code>
                  </TooltipTrigger>
                  <TooltipContent>{evidence.entity_id}</TooltipContent>
                </Tooltip>
              </div>
              <div className={evidenceStyles.headerActions}>
                <Button variant="ghost" size="sm" asChild>
                  <RouterLink to={`/explore/entity/${evidence.entity_id}`}>Explore</RouterLink>
                </Button>
                <Button type="button" variant="ghost" size="sm" onClick={() => void copyText(evidence.entity_id)}>
                  Copy id
                </Button>
              </div>
            </header>

            <div role="status">
              {evidence.evidence.length === 0 ? 'No provenance-backed claims returned for this subject.'
                : `${evidence.evidence.length} claims displayed · ${hasMore ? 'more available · group counts cover displayed claims only' : 'end of returned claims'}`}
            </div>
            {hasMore && <Button size="sm" disabled={loading} onClick={()=>void lookup(true)}>
              {loading ? 'Reading more…' : error ? 'Retry more claims' : 'Show more claims'}
            </Button>}

            {grouped.map(([relation, items]) => (
              <section key={relation} className={evidenceStyles.group}>
                <h4 className={evidenceStyles.groupTitle}>
                  {items[0].type_label || relation}
                  <span className={evidenceStyles.groupCount}>{items.length}{hasMore ? ' shown' : ''}</span>
                </h4>
                <ul className={styles.claims}>
                  {items.map(item => {
                    const sources = [...new Set(splitSources(item.source_label))];
                    return <li key={item.claim_id ?? JSON.stringify([item.type_id,item.object_id])}>
                      <div className={styles.object}>
                        <EntityLink idHex={item.object_id} label={item.object_label} />
                        <IconButton type="button" variant="ghost" aria-label={`Copy reference for ${item.object_label}`}
                          onClick={() => void copyText(item.object_id)}>⧉</IconButton>
                      </div>
                      <Muted>Confidence {formatMu(item.eff_mu) ?? 'unavailable'} · Witnesses {item.witness_count ?? 'unavailable'}</Muted>
                      <details>
                        <summary>{sources.length ? sources.join(' · ') : 'Source names unavailable'}</summary>
                        <div>Object <code>{item.object_id}</code></div>
                        {item.claim_id && <div>Claim <code>{item.claim_id}</code></div>}
                      </details>
                    </li>;
                  })}
                </ul>
              </section>
            ))}
          </div>
        )}
      </div>
    </aside>
  );
}
