import { Link } from 'react-router-dom'
import { apiGet, apiPostJson } from './api/client'
import { useAppStore } from './store'
import type { Story } from './writer/story'

export const writerHome = '/writer'
export const showcasePath = '/writer/studios'
export const studioPath = '/settings'
export const stagePath = '/writer/stage'
export function draftKey() {
  const { tenant, authUser, servicePrincipal, devPrincipal } = useAppStore.getState()
  const identity = authUser ? ['user', authUser.id] : servicePrincipal
    ? [servicePrincipal.kind, servicePrincipal.label] : devPrincipal ? ['dev', devPrincipal] : ['guest']
  return 'laplace.writer.v1.' + JSON.stringify([tenant, ...identity])
}

export function writerRequest<T>(path: string, init: RequestInit = {}) {
  const { authUser, devPrincipal, servicePrincipal } = useAppStore.getState()
  if (!authUser && !devPrincipal && servicePrincipal?.kind !== 'api_key')
    return Promise.reject<T>(new Error('Sign in to Laplace to use the substrate. Drafts autosave on this browser.'))
  const url = '/v1/writer' + path
  const opts = { signal: init.signal ?? undefined }
  if (init.method === 'POST' && typeof init.body === 'string') return apiPostJson<T>(url, init.body, opts)
  if (init.method || init.body) throw Error('Unsupported writer operation')
  return apiGet<T>(url, opts)
}

export function StudioAccess(_props: { books: Story[]; open: (story: Story) => void; fail: (s: string) => void }) {
  const tenant = useAppStore(state => state.tenant)
  return <>
    <div className="rule" />
    <small>Laplace · {tenant}</small>
    <Link className="link" to="/settings">Workspace settings</Link>
    <Link className="link" to="/billing">Plans and usage</Link>
    <Link className="link" to={showcasePath}>For writers & studios</Link>
  </>
}
