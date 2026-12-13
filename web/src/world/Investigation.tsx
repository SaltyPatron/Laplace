import { useEffect, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { Button, Muted } from '@ui';
import { useAppStore } from '../store';
import styles from './Investigation.module.css';

// Only an explicit save persists private filters. Never retain chat, proofs,
// credentials, quotes or arbitrary callback addresses.
const allowedPath = /^\/explore(?:\/(?:sources|warehouse|matchup(?:\/[^/?#]+\/[^/?#]+)?|shape|(?:entity|mesh)\/[a-f0-9]{32}|source\/[\w.%-]+))?$/i;
const fields = new Set(('q other relation lang selected answer offset capacity method type tier matched gc script ' +
  'sources source entity stage layer role detail lens parentOf parentOffset peek peekLens x y presentation inspect ranking grouping band depth breadth limit compare world rank group evidence epoch until from steps spread max_stride seed').split(' '));
const ttl = 24 * 60 * 60 * 1000;

function address(pathname: string, search: string) {
  if (!allowedPath.test(pathname)) return null;
  const params = new URLSearchParams();
  for (const [key, value] of new URLSearchParams(search)) if (fields.has(key)) params.append(key, value);
  if (pathname === '/explore' && !params.size) return null;
  return pathname + (params.size ? '?' + params : '');
}

function restore(key: string) {
  try {
    const raw = sessionStorage.getItem(key);
    if (!raw) return null;
    const {href, time} = JSON.parse(raw);
    const url = new URL(href, location.origin);
    if (!Number.isFinite(time) || time > Date.now() || Date.now() - time >= ttl || address(url.pathname, url.search) !== href)
      return 'expired';
    return href as string;
  } catch { return 'expired'; }
}

export function Investigation() {
  const {tenant, authUser, devPrincipal, servicePrincipal} = useAppStore();
  if (servicePrincipal || (!authUser && !devPrincipal)) return null;
  const key = 'laplace.investigation.v1.' + JSON.stringify([tenant,authUser?.id,devPrincipal]);
  return <Saved key={key} storageKey={key} />;
}

function Saved({storageKey}: {storageKey: string}) {
  const { pathname, search } = useLocation();
  const current = address(pathname, search);
  const [saved, setSaved] = useState(() => restore(storageKey));
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (!saved || saved === 'expired') return;
    const check = () => setSaved(restore(storageKey));
    const timer = window.setInterval(check, 60000);
    window.addEventListener('focus', check);
    return () => { clearInterval(timer); window.removeEventListener('focus', check); };
  }, [saved, storageKey]);
  function change(href: string | null) {
    try {
      if (href) sessionStorage.setItem(storageKey, JSON.stringify({href, time:Date.now()}));
      else sessionStorage.removeItem(storageKey);
      setSaved(href);
      setFailed(false);
    } catch { setFailed(true); }
  }
  if (!current && !(pathname === '/explore' && saved)) return null;
  return <div className={styles.bar}>
    {current && saved !== current && <Button size="sm" variant="ghost" onClick={() => change(current)}>
      {saved ? 'Replace saved view' : 'Save view in this tab'}
    </Button>}
    {saved === 'expired' ? <Muted>Saved view expired or unavailable.</Muted>
      : saved === current ? <Muted>Saved in this tab</Muted>
      : saved && <Link to={saved} onClick={event => {
        const latest = restore(storageKey);
        if (latest !== saved) { event.preventDefault(); setSaved(latest); }
      }}>Resume saved view</Link>}
    {saved && <Button size="sm" variant="ghost" onClick={() => change(null)}>Forget saved view</Button>}
    {failed && <span role="alert">Tab storage is unavailable.</span>}
  </div>;
}
