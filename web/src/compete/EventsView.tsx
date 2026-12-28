import { useRef, useState } from 'react';
import { Link as RouterLink, Route, Routes, useNavigate, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Field, Input, Muted, Panel, ReadStatus, Select, Table, TableScroll, Td, Th, useReadResource } from '@ui';
import { plainMessage } from '../api/client';
import { useAppStore } from '../store';
import { createEvent, createSession, type HostPage, readEvents, readFormats, readSessions } from './api';
import { EventPage } from './EventPage';
import { FrozenNotice } from './Keeping';
import styles from './Events.module.css';

function pageOffset(params: URLSearchParams, key: string) {
  const offset = params.get(key);
  return offset && /^\d+$/.test(offset) && Number.isSafeInteger(Number(offset)) ? Number(offset) : 0;
}

function Pages({ name, page, count }: { name: 'Events' | 'Sessions'; page: HostPage; count: number }) {
  const [params, setParams] = useSearchParams();
  function go(offset: number) {
    const next = new URLSearchParams(params);
    const key = name.toLowerCase() + 'Offset';
    if (offset > 0) next.set(key, String(offset));
    else next.delete(key);
    setParams(next, { preventScrollReset: true });
  }
  return <nav aria-label={name + ' pages'} className={styles.actions}>
    <Muted>{name} · {count ? `${page.offset + 1}–${page.offset + count}` : 'No rows on this page'}
      {page.has_more ? ' · more available' : count ? ' · last page' : ''}</Muted>
    {(page.offset > 0 || page.has_more) && <>
      <Button type="button" variant="ghost" disabled={!page.offset} onClick={() => go(page.offset - page.page_size)}>Previous</Button>
      <Button type="button" variant="ghost" disabled={!page.has_more} onClick={() => go(page.offset + page.page_size)}>Next</Button>
    </>}
  </nav>;
}

export function EventsView() {
  const scope = useAppStore(s => JSON.stringify([s.tenant, s.authUser?.id, s.authorityRevision]));
  return (
    <Routes>
      <Route index element={<EventList key={scope} />} />
      <Route path=":id" element={<EventPage />} />
    </Routes>
  );
}

/** A host's events and the form that makes a new one. A visitor without an account sees what hosting is. */
function EventList() {
  const { tenant, authUser, authProviders, devPrincipal, servicePrincipal } = useAppStore();
  // With no sign-in configured the host runs as one workspace, and that workspace hosts.
  const canHost = !!(authUser || servicePrincipal || devPrincipal) || authProviders.length === 0;
  const scope = JSON.stringify([tenant, authUser?.id]);
  const [params] = useSearchParams();
  const eventOffset = pageOffset(params, 'eventsOffset');
  const sessionOffset = pageOffset(params, 'sessionsOffset');
  const formats = useReadResource({ key: `event-formats ${scope}`, enabled: canHost, read: readFormats });
  const events = useReadResource({ key: `events ${scope} ${eventOffset}`, enabled: canHost, read: signal => readEvents(eventOffset, signal) });
  const sessions = useReadResource({ key: `event-sessions ${scope} ${sessionOffset}`, enabled: canHost, read: signal => readSessions(sessionOffset, signal) });
  const navigate = useNavigate();
  const [title, setTitle] = useState('');
  const [format, setFormat] = useState('');
  // '' is no session, 'new' makes one from the name typed, anything else is an existing session.
  const [session, setSession] = useState('');
  const [selected, setSelected] = useState<{ id: string; title: string } | null>(null);
  const [sessionTitle, setSessionTitle] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const pending = useRef(false);
  const chosen = formats.data?.formats.find((each) => each.id === format) ?? formats.data?.formats[0];

  async function create() {
    if (pending.current || !chosen || !title.trim() || (session === 'new' && !sessionTitle.trim())) return;
    pending.current = true; setBusy(true); setError('');
    try {
      let joined = session || undefined;
      if (session === 'new') {
        const created = await createSession(sessionTitle.trim());
        joined = created.id;
        setSelected(created);
        setSession(created.id);
      }
      const { id } = await createEvent(title.trim(), chosen.id, joined);
      navigate(`/events/${id}`);
    } catch (failure) {
      setError(plainMessage(failure));
    } finally { pending.current = false; setBusy(false); }
  }

  if (!canHost) {
    return (
      <Panel title="Host an event">
        <p>Run a tournament, league night, sweeper or ladder: share one link, let people register themselves, and enter results as they come in.</p>
        <Muted>Sign in to host. Anyone with an event’s link can view it and register without an account.</Muted>
      </Panel>
    );
  }
  return (
    <div className={styles.page}>
      {events.data && <FrozenNotice retention={events.data.retention} />}
      <Panel title="Host an event">
        <form className={styles.create} onSubmit={(submit) => { submit.preventDefault(); void create(); }}>
          <Field label="Title"><Input value={title} maxLength={120} required placeholder="Friday sweeper" onChange={(change) => setTitle(change.target.value)} /></Field>
          <Field label="Format" help={chosen?.summary}>
            <Select value={chosen?.id ?? ''} onChange={(change) => setFormat(change.target.value)}>
              {formats.data?.formats.map((each) => <option key={each.id} value={each.id}>{each.title}</option>)}
            </Select>
          </Field>
          <Field label="Session">
            <Select value={session} disabled={busy} onChange={(change) => {
              const id = change.target.value;
              setSession(id);
              setSelected(sessions.data?.sessions.find(s => s.id === id) ?? null);
            }}>
              <option value="">On its own</option>
              {selected && !sessions.data?.sessions.some(s => s.id === selected.id) &&
                <option value={selected.id}>{selected.title} (selected)</option>}
              {sessions.data?.sessions.map((each) => <option key={each.id} value={each.id}>{each.title}</option>)}
              <option value="new">New session…</option>
            </Select>
          </Field>
          {session === 'new' && (
            <Field label="Session name"><Input value={sessionTitle} maxLength={120} required placeholder="Tuesday league night" onChange={(change) => setSessionTitle(change.target.value)} /></Field>
          )}
          <Button type="submit" loading={busy} disabled={busy || !chosen || !title.trim() || (session === 'new' && !sessionTitle.trim())}>Create event</Button>
        </form>
        <ReadStatus label="Sessions" resource={sessions} />
        {sessions.data && <Pages name="Sessions" page={sessions.data} count={sessions.data.sessions.length} />}
        {formats.data && (
          <Muted>Events of up to {formats.data.free_entrants} entrants are free to host. Larger ones cost a flat hosting fee, or nothing extra on the League plan. Events in the same session share one fee: once one is paid for, the rest start free for {formats.data.session_hours} hours. Laplace never handles entry fees or prizes.</Muted>
        )}
        {error && <ErrorText role="alert">{error}</ErrorText>}
      </Panel>
      <Panel title="Arena & events">
        <ReadStatus label="Your events" resource={events} />
        {events.data && <Pages name="Events" page={events.data} count={events.data.competitions.length} />}
        {events.data && !eventOffset && events.data.competitions.length === 0 && <Muted>No events yet. Create one above and share its link.</Muted>}
        {events.data && events.data.competitions.length > 0 && (
          <TableScroll>
            <Table>
              <thead><tr><Th scope="col">Event</Th><Th scope="col">Session</Th><Th scope="col">Format</Th><Th scope="col">Status</Th><Th scope="col" className={styles.number}>Entrants</Th><Th scope="col">Leaderboard</Th></tr></thead>
              <tbody>
                {events.data.competitions.map((event) => (
                  <tr key={event.id}>
                    <Td><RouterLink to={`/events/${event.id}`}>{event.title}</RouterLink></Td>
                    <Td>{event.session_title ?? (event.session_linked || event.session ? 'Session unavailable' : 'Standalone')}</Td>
                    <Td>{formats.data?.formats.find((each) => each.id === event.format)?.title ?? event.format}</Td>
                    <Td>{event.status === 'registration' ? 'Registration open' : 'Under way'}</Td>
                    <Td className={styles.number}>{event.entrants}</Td>
                    <Td><RouterLink to={`/events/${event.id}`}>Bracket &amp; standings</RouterLink></Td>
                  </tr>
                ))}
              </tbody>
            </Table>
          </TableScroll>
        )}
      </Panel>
    </div>
  );
}
