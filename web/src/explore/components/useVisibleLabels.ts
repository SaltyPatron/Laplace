import { useCallback, useEffect, useRef, useState } from 'react';
import { exploreLabels } from '../api';

// One observation per occurrence, one lookup per distinct visible handle.
// The caller remounts this hook on authority changes and when the tree closes.
export function useVisibleLabels(tenant: string, maxTier: number) {
  const [labels, setLabels] = useState<Record<string, string | null>>({});
  const [failure, setFailure] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const rows = useRef(new Set<Element>());
  const observer = useRef<{ active: IntersectionObserver; visible: Map<Element, string> } | null>(null);
  const watch = useCallback((element: Element) => {
    rows.current.add(element);
    observer.current?.active.observe(element);
    return () => {
      rows.current.delete(element);
      observer.current?.active.unobserve(element);
      observer.current?.visible.delete(element);
    };
  }, []);

  useEffect(() => {
    const known = new Set<string>();
    setLabels({});
    setFailure(false);
    const controller = new AbortController();
    const visible = new Map<Element, string>();
    let loading = false;
    let frame = 0;
    function schedule() {
      if (!frame && !loading) frame = requestAnimationFrame(flush);
    }
    async function flush() {
      frame = 0;
      const ids = [...new Set(visible.values())].filter(id => !known.has(id)).slice(0, 64);
      if (!ids.length) return;
      loading = true;
      try {
        const result = await exploreLabels(ids, maxTier, { tenant, signal: controller.signal });
        if (controller.signal.aborted) return;
        if (ids.some(id => !Object.hasOwn(result, id))) throw new Error('Missing label result');
        for (const id of ids) known.add(id);
        setLabels(previous => ({ ...previous, ...result }));
        loading = false;
        schedule();
      } catch {
        if (!controller.signal.aborted) setFailure(true);
      }
    }
    const active = new IntersectionObserver(entries => {
      for (const entry of entries) {
        const id = entry.target.getAttribute('data-id');
        if (entry.isIntersecting && rows.current.has(entry.target) && id) visible.set(entry.target, id);
        else visible.delete(entry.target);
      }
      schedule();
    });
    observer.current = { active, visible };
    for (const row of rows.current) active.observe(row);
    return () => {
      observer.current = null;
      active.disconnect();
      cancelAnimationFrame(frame);
      controller.abort();
    };
  }, [tenant, maxTier, attempt]);

  return { labels, watch, failure, retry() { setFailure(false); setAttempt(n => n + 1); } };
}
