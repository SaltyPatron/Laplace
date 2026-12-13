import { useLayoutEffect, useRef } from 'react';
import { useLocation, useNavigationType } from 'react-router-dom';

const pane = '[data-collection-master], [data-collection-detail], [data-inspector-body]';
type Origin = { marker: string; page: number; offsets: number[] };

// Mounted inside the authority-keyed shell. Only remember explicit return targets
// and offsets, never a response body, request, label or URL.
export function useInvestigationReturn() {
  const {key} = useLocation();
  const navigation = useNavigationType();
  const entries = useRef(new Map<string, Origin>());
  useLayoutEffect(() => {
    const history = entries.current;
    const origin = navigation === 'POP' && history.get(key);
    const panes = () => Array.from(document.querySelectorAll<HTMLElement>(pane));
    const remember = (event: MouseEvent) => {
      if (event.button || event.ctrlKey || event.metaKey || event.shiftKey || !(event.target instanceof Element)) return;
      const control = event.target.closest<HTMLElement>('[data-return-key], [data-return-origin]');
      const marker = control?.dataset.returnOrigin ?? control?.dataset.returnKey;
      if (!marker) return;
      history.delete(key);
      if (history.size >= 50) history.delete(history.keys().next().value!);
      history.set(key, {marker, page:window.scrollY, offsets:panes().map(p => p.scrollTop)});
    };
    document.addEventListener('click', remember, true);
    const controller = new AbortController();
    let observer: MutationObserver | undefined;
    let timer: number | undefined;
    const stop = () => {
      controller.abort();
      observer?.disconnect();
      window.clearTimeout(timer);
    };
    if (origin) {
      const restore = () => {
        const target = document.querySelector<HTMLElement>('[data-return-key="' + CSS.escape(origin.marker) + '"]');
        if (!target || target.closest('[inert]') || !target.getClientRects().length) return;
        window.scrollTo({top:origin.page, behavior:'instant'});
        panes().forEach((p,i) => { if (i < origin.offsets.length) p.scrollTop = origin.offsets[i]; });
        target.focus({preventScroll:true});
        target.scrollIntoView({block:'nearest', behavior:'instant'});
        stop();
      };
      for (const name of ['keydown','pointerdown','wheel','touchstart'])
        document.addEventListener(name, stop, {capture:true, signal:controller.signal});
      observer = new MutationObserver(restore);
      observer.observe(document.body, {childList:true, subtree:true});
      timer = window.setTimeout(stop, 10000);
      restore();
    }
    return () => { stop(); document.removeEventListener('click', remember, true); };
  }, [key,navigation]);
}
