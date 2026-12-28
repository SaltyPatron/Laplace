import { useSearchParams } from 'react-router-dom';
import { lazy, Suspense, useEffect, useRef } from 'react';
import { LoadingText } from '../ui/primitives/Text';
import { Icon } from '../ui/icons';
import { UnstyledButton } from '../ui/primitives/UnstyledButton';
import { useEntityLabels, useInspector } from './inspector';
import styles from './InspectorDrawer.module.css';

const SubjectView = lazy(() => import('../lenses/SubjectView').then((m) => ({ default: m.SubjectView })));

/** Right-hand drawer: the subject under inspection, from anywhere, without leaving the page. */
export function InspectorDrawer({overlay, inactive}: {overlay:boolean; inactive:boolean}) {
  const { current, close, pin } = useInspector();
  const label = useEntityLabels((state) => (current ? state.labels[current] : undefined));
  const [params, setParams] = useSearchParams();
  const panel = useRef<HTMLElement>(null);

  const closeRef = useRef(close);
  closeRef.current = close;
  const visible = !!current;
  // On narrow screens the shell becomes inert before this effect runs.
  // Remember the actual occurrence while it still has keyboard focus.
  const origin = useRef<HTMLElement | null>(null);
  useEffect(() => {
    if (!visible) {
      const remember = (event: FocusEvent) => {
        if (event.target instanceof HTMLElement) origin.current = event.target;
      };
      document.addEventListener('focusin', remember);
      return () => document.removeEventListener('focusin', remember);
    }
    const previous = origin.current ?? document.activeElement;
    panel.current?.focus({ preventScroll: true });
    const onKey = (event: KeyboardEvent) => { if (event.key === 'Escape' && !event.defaultPrevented && !panel.current?.inert &&
      !document.querySelector('[role="dialog"][aria-modal="true"]:not([data-inspector])')) closeRef.current(); };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
      origin.current = null;
      if (previous instanceof HTMLElement && previous.isConnected) previous.focus({ preventScroll: true });
    };
  }, [visible]);

  if (!current) return null;
  return (
    <aside ref={panel} inert={inactive} role={overlay ? "dialog" : undefined} aria-modal={overlay || undefined} tabIndex={-1} className={styles.drawer} aria-label={`Inspector: ${label ?? current}`} data-inspector>
      <header className={styles.head}>
        <div className={styles.title}>
          <span className={styles.eyebrow}>Inspecting</span>
          <h2>{label ?? current.slice(0, 12)}</h2>
        </div>
        <UnstyledButton type="button" className={styles.iconButton} onClick={pin} title="Open as a full page" aria-label="Open as a full page"><Icon name="external" /></UnstyledButton>
        <UnstyledButton type="button" className={styles.iconButton} onClick={close} title="Close (Esc)" aria-label="Close inspector"><Icon name="close" /></UnstyledButton>
      </header>
      <div data-inspector-body className={styles.body}>
        <Suspense fallback={<LoadingText>Opening…</LoadingText>}>
          <SubjectView key={current} id={current} lens={params.get('peekLens') ?? 'means'} onLensChange={lens => {
            const next = new URLSearchParams(params);
            next.set('peekLens', lens);
            setParams(next, { preventScrollReset: true });
          }} />
        </Suspense>
      </div>
    </aside>
  );
}
