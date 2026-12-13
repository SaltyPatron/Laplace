import { useLayoutEffect, useRef, type ReactNode } from 'react';
import { Button } from '../../primitives/Button';
import styles from './MasterDetail.module.css';

export function MasterDetail({ label, master, selected, onBack, children }: {
  label: string;
  master: ReactNode;
  selected: boolean;
  onBack: () => void;
  children: ReactNode;
}) {
  const origin = useRef<HTMLElement | null>(null);
  const back = useRef<HTMLDivElement>(null);
  const previous = useRef(selected);
  useLayoutEffect(() => {
    if (selected && !previous.current && back.current?.offsetWidth) back.current.querySelector('button')?.focus();
    if (!selected && previous.current && origin.current?.isConnected) origin.current.focus();
    previous.current = selected;
  }, [selected]);
  // The layout follows the space the workspace actually has, not the window: beside the rail a
  // wide window can still leave too little room for two panes.
  return <section aria-label={label} className={styles.workspace}>
    <div className={`${styles.panes} ${selected ? styles.selected : ''}`}>
      <div className={styles.master} data-collection-master
        onFocusCapture={event => { origin.current = event.target; }}
        onClickCapture={event => {
          if (event.target instanceof Element) origin.current = event.target.closest<HTMLElement>('button, a, [tabindex]') ?? origin.current;
        }}>{master}</div>
      <article className={styles.detail} aria-label="Selected record" data-collection-detail onKeyDown={event => {
        if (event.key !== 'Escape' || event.defaultPrevented || !back.current?.offsetWidth ||
          document.querySelector('[aria-modal="true"], [data-inspector]') ||
          (event.target instanceof Element && event.target.closest('input, textarea, select, [contenteditable]'))) return;
        event.preventDefault();
        onBack();
      }}>
        {selected && <div ref={back} className={styles.back}><Button variant="ghost" onClick={onBack}>Back to results</Button></div>}
        {children}
      </article>
    </div>
  </section>;
}
