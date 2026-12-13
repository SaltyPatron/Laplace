import { createContext, useContext } from 'react';
import { useLocation } from 'react-router-dom';
import { apiGet } from '../api/client';
import { useReadResource } from '@ui';
import { useAppStore } from '../store';

export interface PlatformRole { id: string; name: string; description: string; permissions: string[] }
export interface Access {
  authenticated: boolean; userId: string | null;
  workspace: { tenantId: string; role: string | null };
  platform: { role: string | null; permissions: string[] };
  roles: PlatformRole[];
}
// The shell owns the live permission read. Nested consumers subscribe to that
// same resource without issuing another read as each lazy module mounts.
export const AccessOwner = createContext(false);
export function useAccess() {
  const nested = useContext(AccessOwner);
  const operations = useLocation().pathname === '/operator';
  const { tenant, authUser, authReady, devPrincipal } = useAppStore();
  return useReadResource({ key: JSON.stringify(['access', tenant, authUser?.id, devPrincipal, operations]), enabled: authReady && !nested,
    read: (signal) => apiGet<Access>('/v1/access', { signal }) });
}
export const roleName = (role: string | null | undefined) => ({ owner: 'Owner', admin: 'Administrator', member: 'Member',
  administrator: 'Platform administrator', operator: 'Operations manager', observer: 'Observer',
}[role ?? ''] ?? 'No platform role');

export function usePlatformAccess() {
  const access = useAccess();
  const tenant = useAppStore(state => state.tenant);
  const permissions = access.status === 'ready' && access.data?.authenticated && access.data.workspace?.tenantId === tenant
    ? access.data.platform?.permissions ?? [] : [];
  const canAdmin = ['platform.read', 'platform.access.manage', 'platform.maintain']
    .some(permission => permissions.includes(permission));
  return { access, permissions, canAdmin };
}
