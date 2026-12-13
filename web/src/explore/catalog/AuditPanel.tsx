import { Button, Muted, Panel, ReadStatus, Table, Td, Th, useReadResource } from '@ui';
import { apiPost, PaymentRequiredError } from '../../api/client';
import { useAppStore } from '../../store';
import { useExploreStore } from '../store';
import { GatePrompt } from '../components/GatePrompt';

interface Count { metric: string; value: number | null }

/** "attestations(MEASURED)" → { label: "Attestations", how: "counted" }. */
export function describeMetric(metric: string): { label: string; how: string } {
  const match = /^(.*?)\s*\((MEASURED|ESTIMATE|ESTIMATED)\)\s*$/i.exec(metric);
  const name = (match ? match[1] : metric).replaceAll('_', ' ').trim();
  const how = !match
    ? /^(entities|attestations|physicalities|consensus|attestation_rows|standing_rows)$/.test(metric)
      ? 'estimated from storage statistics'
      : metric === 'registered_witness_rows' ? 'counted registrations' : 'method unspecified'
    : /^MEASURED$/i.test(match[2]) ? 'counted' : 'estimated from storage statistics';
  return { label: name.charAt(0).toUpperCase() + name.slice(1), how };
}

export function AuditPanel() {
  const { tenant, quoteId } = useAppStore();
  const exploreQuote = useExploreStore((s) => s.quoteId);
  const quote = exploreQuote || quoteId;
  const audit = useReadResource({
    enabled: false, key: JSON.stringify(['audit-report', tenant, quote]),
    read: signal => apiPost<{ report: { counts: Count[] } }>(
      '/v1/audit/report', { include_consensus: true, include_convergence: true },
      { tenant, quoteId: quote, signal }),
  });
  const report = audit.data?.report;
  const counts = report?.counts ?? [];
  return (
    <Panel title="Audit" actions={<Button variant="ghost" size="sm" loading={audit.busy} onClick={() => void audit.refresh()}>{report ? 'Run again' : 'Run audit'}</Button>}>
      {audit.status === 'idle' && <Muted>Run the audit to request a fresh report. This operation may incur a charge.</Muted>}
      {audit.updatedAt != null && <Muted>Audit report · workspace {tenant} · received {new Date(audit.updatedAt).toLocaleString()}</Muted>}
      {audit.error instanceof PaymentRequiredError ? (
        <GatePrompt
          serviceId="audit.deep_report"
          label="Deep substrate audit report."
          onReady={() => undefined}
        />
      ) : report && counts.length === 0 ? (
        <Muted>The audit returned no counts.</Muted>
      ) : counts.length > 0 ? (
        <Table>
          <thead>
            <tr><Th>What</Th><Th>Amount</Th><Th>How</Th></tr>
          </thead>
          <tbody>
            {counts.map((c) => {
              const { label, how } = describeMetric(c.metric);
              return (
                <tr key={c.metric}>
                  <Td>{label}</Td>
                  <Td>{c.value == null ? 'not available' : c.value.toLocaleString()}</Td>
                  <Td>{c.value == null ? 'this count was not taken' : how}</Td>
                </tr>
              );
            })}
          </tbody>
        </Table>
      ) : null}
      {!(audit.error instanceof PaymentRequiredError) && <ReadStatus label="Audit" resource={audit} />}
    </Panel>
  );
}
