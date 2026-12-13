import { useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { Banner, Button, ErrorText, Muted, ReadStatus, Table, TableScroll, Td, Th, useReadResource } from '@ui';
import {
  apiGet, apiGetCached, apiPost, type BillingCatalogResponse, type BillingPlansResponse,
  type EntitlementsResponse, type PlanSubscribeResponse, type UsageResponse,
} from '../api/client';
import type { components } from '../api/types.gen';
import { AccountControls } from '../auth/AccountControls';
import { useAppStore } from '../store';
import { formatCents, formatCurrencyCents as amount } from './amounts';
import { humanizeIdentifier, serviceLabel, workspaceLabel } from './labels';
import { RoyaltiesSection } from './RoyaltiesSection';
import styles from './BillingView.module.css';

type PatreonStatusResponse = {
  oauth_configured: boolean;
  webhook_configured: boolean;
  campaign_id?: string | null;
  tenant: string;
  linked: boolean;
  patreon_user_id?: string | null;
  patreon_email?: string | null;
  tier?: string | null;
  pledge_cents: number;
  status: string;
  mapped_plan_id?: string | null;
  granted_packages: string[];
  updated_at?: string | null;
};

export function BillingView() {
  const { tenant, authUser } = useAppStore();
  // Reads and pending mutation receipts cannot cross a tenant or identity change.
  // Auth readiness alone must not remount public catalog reads and duplicate requests.
  return <BillingWorkspace key={JSON.stringify([tenant, authUser?.id])} tenant={tenant} />;
}

function BillingWorkspace({ tenant }: { tenant: string }) {
  const { authUser, authProviders, authReady } = useAppStore();
  const signedIn = authReady && !!authUser;
  const plansRead = useReadResource({
    publicPricing: true, key: JSON.stringify(['billing-plans', tenant]),
    read: (signal) => apiGetCached<BillingPlansResponse>('/v1/billing/plans', 60_000, { tenant, signal }),
  });
  const servicesRead = useReadResource({
    publicPricing: true, key: JSON.stringify(['billing-catalog', tenant]),
    read: (signal) => apiGetCached<BillingCatalogResponse>('/v1/billing/catalog', 60_000, { tenant, signal }),
  });
  const usageRead = useReadResource({
    key: JSON.stringify(['billing-usage', tenant, authUser?.id]),
    enabled: signedIn,
    read: async signal => {
      const response=await apiGet<UsageResponse>('/v1/billing/usage',{tenant,signal});
      if ((response.tenant && response.tenant!==tenant) || response.entries.some(e=>e.tenant && e.tenant!==tenant))
        throw new Error('Usage belongs to a different workspace.');
      return response;
    },
  });
  const entitlementsRead = useReadResource({
    key: JSON.stringify(['billing-entitlements', tenant, authUser?.id]),
    enabled: signedIn,
    read: (signal) => apiGet<EntitlementsResponse>('/v1/billing/entitlements', { tenant, signal }),
  });
  const accountRead = useReadResource({
    key: JSON.stringify(['billing-permissions', tenant, authUser?.id]),
    enabled: signedIn,
    read: (signal) => apiGet<{
      tenantId: string;
      workspaces: { tenantId: string; displayName?: string | null; role: string }[];
      configuration?: { billingEnforced: boolean; stripeConfigured: boolean; stripeMode: string; commercialCatalogApproved: boolean };
    }>(
      '/v1/account', { tenant, signal }),
  });
  const current = accountRead.data?.workspaces.find((workspace) => workspace.tenantId === tenant);
  const canManage = signedIn && accountRead.status === 'ready' && accountRead.data?.tenantId === tenant
    && (current?.role === 'owner' || current?.role === 'admin');
  const [selected,setSelected]=useState('');
  const quote=useReadResource({
    key:JSON.stringify(['usage-quote',tenant,authUser?.id,selected]),
    enabled:signedIn && !!selected,
    read:async signal=>{
      const response=await apiGet<components['schemas']['QuoteStatusResponse']>('/v1/billing/quotes/'+encodeURIComponent(selected),{tenant,signal});
      if(response.tenant!==tenant || response.quote_id!==selected) throw new Error('Unexpected quote identity.');
      return response;
    },
  });
  const [checkout, setCheckout] = useState<PlanSubscribeResponse | null>(null);
  const [error, setError] = useState('');
  const [pendingPlan, setPendingPlan] = useState<string | null>(null);
  const [patreonPending, setPatreonPending] = useState(false);
  const [patreonError, setPatreonError] = useState('');
  const [refreshTick, setRefreshTick] = useState(0);
  const patreonRead = useReadResource({
    key: JSON.stringify(['billing-patreon', tenant, authUser?.id]),
    enabled: signedIn,
    read: (signal) => apiGet<PatreonStatusResponse>('/v1/billing/patreon/status', { tenant, signal }),
  });
  const submitting = useRef(false);
  const plans = (plansRead.data?.data ?? []).filter((plan) => plan.active !== false);
  const services = (servicesRead.data?.data ?? []).filter((service) => service.active !== false);
  const usage = usageRead.data;
  const entitlements = entitlementsRead.data?.data ?? [];
  const managedSubscription = entitlements.find((entry) =>
    !!entry.stripe_subscription_id && ['active', 'trialing', 'past_due', 'unpaid', 'incomplete', 'paused'].includes(entry.status));
  const catalogCurrencies = [...new Set([
    ...plans.map((plan) => plan.currency), ...services.map((service) => service.currency),
  ].filter(Boolean))];
  const usageCurrency = catalogCurrencies.length === 1 ? catalogCurrencies[0] : null;
  const workspaceName = workspaceLabel(current?.displayName);
  const serviceName = (id: string) => serviceLabel(id, services.find((service) => service.service_id === id)?.display_name);
  const planName = (id: string) => plans.find((plan) => plan.plan_id === id)?.name?.trim() || humanizeIdentifier(id);
  const checkoutEnabled = accountRead.data?.configuration?.stripeMode !== 'live'
    || accountRead.data.configuration?.commercialCatalogApproved === true;

  function refreshBilling() {
    setSelected(''); setCheckout(null); setError(''); setPatreonError('');
    void plansRead.refresh(); void servicesRead.refresh();
    if (signedIn) {
      void usageRead.refresh();
      void entitlementsRead.refresh();
      void accountRead.refresh();
      void patreonRead.refresh();
      setRefreshTick((t) => t + 1);
    }
  }

  async function connectPatreon() {
    if (patreonPending || !signedIn) return;
    setPatreonPending(true);
    setPatreonError('');
    try {
      const res = await apiGet<{ authorize_url?: string | null }>('/v1/billing/patreon/connect', { tenant });
      if (res.authorize_url) window.location.assign(res.authorize_url);
      else setPatreonError('Patreon connect URL was not returned by the server.');
    } catch (failure) {
      setPatreonError(failure instanceof Error ? failure.message : 'Unable to start Patreon link.');
    } finally {
      setPatreonPending(false);
    }
  }

  async function subscribe(planId: string) {
    if (!planId || submitting.current || !canManage) return;
    submitting.current = true;
    setPendingPlan(planId);
    setError('');
    setCheckout(null);
    try {
      const revision=useAppStore.getState().authorityRevision;
      const result = await apiPost<PlanSubscribeResponse>(
        `/v1/billing/plans/${encodeURIComponent(planId)}/subscribe`, { tenant }, { tenant });
      if(useAppStore.getState().authorityRevision!==revision) return;
      setCheckout(result);
      if (result.stripe_checkout_url) window.location.assign(result.stripe_checkout_url);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Subscription checkout failed.');
    } finally {
      submitting.current = false;
      setPendingPlan(null);
    }
  }

  async function manageBilling() {
    if (submitting.current || !canManage) return;
    submitting.current = true; setPendingPlan('portal'); setError('');
    try {
      const result = await apiPost<{ url: string }>('/v1/billing/portal', {}, { tenant });
      window.location.assign(result.url);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : 'Billing management failed.');
    } finally {
      submitting.current = false; setPendingPlan(null);
    }
  }

  return <div className={styles.root}>
    <h1>Workspace subscription and billing</h1>
    <p><Link to="/settings">Manage company settings, members, API keys, and invoices</Link></p>
    <Button variant="ghost" disabled={pendingPlan != null} onClick={refreshBilling}>Refresh billing</Button>
    {error && <ErrorText role="alert">{error}</ErrorText>}
    {!authReady ? <Muted>Loading account…</Muted> : !authUser ? <Banner>
      <p>Sign in to choose your company workspace and subscribe.</p>
      <AccountControls user={null} providers={authProviders} returnUrl="/billing" />
      {authProviders.length === 0 && <ErrorText>No browser sign-in provider is configured on this host.</ErrorText>}
    </Banner> : <>
      <p>Billing workspace: <strong title={tenant}>{workspaceName}</strong>. {!canManage && accountRead.status === 'ready'
        && 'Only workspace owners and administrators can purchase or change subscriptions.'}</p>
      <ReadStatus label="Workspace permissions" resource={accountRead} />
    </>}
    {accountRead.data?.configuration?.stripeMode === 'sandbox' && <Banner>
      <strong>Stripe sandbox.</strong> Checkout, signed webhooks, subscription state, invoices, and the customer portal are exercised here without moving real money.
    </Banner>}
    {accountRead.data?.configuration && !accountRead.data.configuration.billingEnforced && <Banner>
      <strong>Development access remains open.</strong> Payment does not unlock or withhold functionality on this host; subscriptions can be tested without turning development into a paywall.
    </Banner>}
    {accountRead.data?.configuration?.stripeMode === 'live' && !accountRead.data.configuration.commercialCatalogApproved && <Banner>
      <strong>Live checkout is intentionally disabled.</strong> The operator must approve the measured commercial catalog before Laplace can accept real payments; development and existing account access remain available.
    </Banner>}
    <p className={styles.principle}>Every plan works with the same shared Laplace knowledge. Plans differ in included service allowances, how deep and broad each request can go, how many requests run at once, and support—not in what Laplace can know.</p>
    {signedIn && <section className={styles.current} aria-labelledby="current-subscription">
      <div className={styles.sectionHead}>
        <h2 id="current-subscription">Current subscription</h2>
        {canManage && managedSubscription && <Button variant="ghost" loading={pendingPlan === 'portal'}
          disabled={pendingPlan != null} onClick={() => void manageBilling()}>Manage subscription and invoices</Button>}
      </div>
      <ReadStatus label="Subscription" resource={entitlementsRead} />
      {entitlementsRead.data && entitlements.length === 0 && <Muted>No subscription is recorded for this workspace.</Muted>}
      {entitlements.map((entry) => <div className={styles.entitlement} key={`${entry.plan_id}:${entry.stripe_subscription_id ?? 'none'}`}>
        <div><strong title={entry.plan_id}>{planName(entry.plan_id)}</strong> · {humanizeIdentifier(entry.status)}</div>
        <Muted>{new Date(entry.period_start).toLocaleDateString()} through {new Date(entry.period_end).toLocaleDateString()}</Muted>
        {Object.keys(entry.monthly_credits ?? {}).length > 0 && <ul className={styles.credits} aria-label="Remaining included service allowances">
          {Object.entries(entry.monthly_credits).map(([service, allowance]) => {
            const used = entry.used_credits?.[service] ?? 0;
            return <li key={service}><span title={service}>{serviceName(service)}</span><span>{remaining(allowance, used)} remaining</span></li>;
          })}
        </ul>}
      </div>)}
    </section>}
    {signedIn && <section className={styles.current} aria-labelledby="patreon-membership">
      <div className={styles.sectionHead}>
        <h2 id="patreon-membership">Patreon membership</h2>
        {patreonRead.data?.oauth_configured && !patreonRead.data.linked && (
          <Button variant="ghost" loading={patreonPending} disabled={patreonPending} onClick={() => void connectPatreon()}>
            Connect Patreon
          </Button>
        )}
      </div>
      <ReadStatus label="Patreon membership" resource={patreonRead} />
      {patreonError && <ErrorText role="alert">{patreonError}</ErrorText>}
      {patreonRead.data && (
        <div className={styles.entitlement}>
          {patreonRead.data.linked ? (
            <>
              <div>
                <strong>{patreonRead.data.tier || 'Patron'}</strong> · {humanizeIdentifier(patreonRead.data.status)} · {amount(patreonRead.data.pledge_cents, 'usd')}/mo
              </div>
              {patreonRead.data.mapped_plan_id && (
                <Muted>Mapped plan: {planName(patreonRead.data.mapped_plan_id)}</Muted>
              )}
              {patreonRead.data.granted_packages.length > 0 && (
                <Muted>Granted knowledge packages: {patreonRead.data.granted_packages.join(', ')}</Muted>
              )}
              {patreonRead.data.patreon_email && (
                <Muted>Linked account: {patreonRead.data.patreon_email}</Muted>
              )}
            </>
          ) : (
            <>
              <Muted>No Patreon membership is linked to this workspace.</Muted>
              {!patreonRead.data.oauth_configured && (
                <Muted>Patreon OAuth is not configured on this host.</Muted>
              )}
            </>
          )}
        </div>
      )}
    </section>}
    <h2>Plans</h2>
    <ReadStatus label="Plans" resource={plansRead} />
    {plansRead.data && plans.length === 0 && <Muted>No plans were returned by the catalog.</Muted>}
    <div className={styles.planGrid}>
      {plans.map((plan) => <div key={plan.plan_id} className={styles.planCard}>
        <h3>{plan.name}</h3>
        <p className={styles.price}>{plan.monthly_price_cents == null ? 'Price not reported' : `${amount(plan.monthly_price_cents, plan.currency)}/mo`}</p>
        <Muted>{plan.description}</Muted>
        <strong className={styles.allowanceTitle}>Included monthly service allowances</strong>
        <ul className={styles.credits}>
          {Object.entries(plan.monthly_credits ?? {}).map(([service, credits]) => <li key={service}>
            <span title={service}>{serviceName(service)}</span><span>{credits.toLocaleString()}</span>
          </li>)}
        </ul>
        <Muted>Renews monthly until canceled. Changes, invoices, payment methods, and cancellation are available in Stripe's customer portal.</Muted>
        {managedSubscription ? <Button disabled={pendingPlan != null || !canManage} loading={pendingPlan === 'portal'}
          onClick={() => void manageBilling()}>{managedSubscription.plan_id === plan.plan_id ? 'Current plan — manage' : 'Manage current plan'}</Button>
          : <Button disabled={!canManage || !checkoutEnabled || !plan.plan_id || pendingPlan != null} loading={pendingPlan === plan.plan_id}
            onClick={() => void subscribe(plan.plan_id ?? '')}>Subscribe — {amount(plan.monthly_price_cents, plan.currency)}/month</Button>}
      </div>)}
    </div>
    {checkout && <Banner>
      <strong title={checkout.plan_id}>{planName(checkout.plan_id)}</strong> — {amount(checkout.amount_cents, checkout.currency)}, status: {humanizeIdentifier(checkout.status).toLowerCase()}.{' '}
      {checkout.stripe_checkout_url ? <a href={checkout.stripe_checkout_url} target="_blank" rel="noreferrer">Continue to secure checkout</a>
        : <span>Checkout is unavailable. No subscription has been activated by this request.</span>}
    </Banner>}
    <h2>Metered services</h2>
    <ReadStatus label="Metered services" resource={servicesRead} />
    {servicesRead.data && services.length === 0 && <Muted>No services were returned by the catalog.</Muted>}
    {services.length > 0 && <TableScroll className={styles.catalogScroll}>
      <Table className={styles.catalog}>
        <thead><tr><Th>Service</Th><Th>Unit</Th><Th>Unit price</Th><Th>Base fee</Th></tr></thead>
        <tbody>{services.map((service) => <tr key={service.service_id}>
          <Td title={service.service_id}>{serviceLabel(service.service_id, service.display_name)}</Td><Td>{service.unit}</Td>
          <Td>{amount(service.unit_price_cents, service.currency)}</Td>
          <Td>{amount(service.base_fee_cents, service.currency)}</Td>
        </tr>)}</tbody>
      </Table>
    </TableScroll>}
    <h2>Usage — <span title={tenant}>{signedIn ? workspaceName : 'this workspace'}</span></h2>
    {!signedIn ? <Muted>Sign in to view workspace usage.</Muted> : <ReadStatus label="Usage" resource={usageRead} />}
    {usage && (usage.entries?.length ? <>
      <p>Recorded total: {usageCurrency ? amount(usage.total_amount_cents, usageCurrency) : formatCents(usage.total_amount_cents)}</p>
      <TableScroll className={styles.catalogScroll}>
        <Table className={styles.catalog}>
          <thead><tr><Th>Service</Th><Th>Units</Th><Th>Recorded amount</Th><Th>Executed</Th><Th>Quote</Th></tr></thead>
          <tbody>{usage.entries.map((entry, index) => <tr key={index}>
            <Td title={entry.serviceId}>{serviceName(entry.serviceId)}</Td><Td>{entry.units}</Td>
            <Td>{formatCents(entry.amountCents)}</Td>
            <Td>{entry.executedAt ? new Date(entry.executedAt).toLocaleString() : 'Not reported'}</Td>
            <Td>{entry.quoteId ? <Button variant="ghost" onClick={()=>setSelected(entry.quoteId)}>{entry.quoteId}</Button> : 'Unavailable'}</Td>
          </tr>)}</tbody>
        </Table>
      </TableScroll>
      {selected && <section aria-label="Quote reconciliation">
        <Button variant="ghost" onClick={()=>setSelected('')}>Close quote</Button>
        <ReadStatus label="Recorded quote" resource={quote}/>
        {quote.data && quote.status==='ready' && <QuoteDetail entry={quote.data} usage={usage}/>}
      </section>}
      <Muted>Laplace records admitted work and its quoted amount. Stripe invoices remain the authoritative paid total.</Muted>
    </> : <Muted>No usage recorded for this workspace.</Muted>)}
    <RoyaltiesSection
      tenant={tenant}
      authUserId={authUser?.id}
      signedIn={signedIn}
      refreshSignal={refreshTick}
      serviceName={serviceName}
    />
  </div>;
}

function remaining(allowance: number | string, used: number | string): string {
  try { return (BigInt(allowance) - BigInt(used)).toLocaleString(); }
  catch { return '—'; }
}

function QuoteDetail({entry,usage}:{entry:components['schemas']['QuoteStatusResponse'];usage:UsageResponse}){
  const rows=usage.entries.filter(row=>row.quoteId===entry.quote_id);
  const matches=rows.length===1 && entry.consumed===true && rows[0].serviceId===entry.service_id
    && String(rows[0].amountCents)===String(entry.amount_cents) && String(rows[0].units)===String(entry.units);
  return <>
    <p><code>{entry.quote_id}</code> · {entry.service_id} · {entry.units} units · {amount(entry.amount_cents,entry.currency)}</p>
    <p>{entry.status} · {entry.consumed?'Consumed':'Not consumed'} · expiry {entry.expires_at ? new Date(entry.expires_at).toLocaleString() : 'unavailable'}</p>
    <p role="status">{matches ? 'One matching usage entry' : `Check this quote against its ${rows.length} visible usage entries.`}</p>
  </>;
}
