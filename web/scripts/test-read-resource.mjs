// Executes the production transport/read controller, not a copied implementation.
// HTTP tests use injected fetch responses.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import test from 'node:test';
import { loadSourceModule } from './test-source-module.mjs';
const require = createRequire(import.meta.url);
const ts = require('typescript');
// Identify the actual bytes executed by the runner; a checkout label alone is
// not proof that a reused work directory contains this publication's files.
for (const path of ['test-read-resource.mjs', '../src/ui/lib/readResource.ts', '../src/ui/hooks/useReadResource.ts', '../src/ui/composites/Field/Field.tsx', '../src/ui/index.ts']) {
  const bytes = await readFile(new URL(path, import.meta.url));
  console.log(`WORKSPACE_TEST_INPUT ${path} sha256=${createHash('sha256').update(bytes).digest('hex')}`);
}
async function load(relative) {
  return loadSourceModule(new URL(relative, import.meta.url));
}
const { ReadResource } = await load('../src/ui/lib/readResource.ts');
const { apiFetch, apiGet, apiPost, apiPostJson, apiPutText, ApiError, PaymentRequiredError } = await load('../src/api/client.ts');
const deferred = () => {
  let resolve, reject;
  const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
};
const tick = () => Promise.resolve();

test('idle cancellation does not create a false cancelled initial state', () => {
  const read = new ReadResource(); const before = read.getSnapshot();
  read.cancel(); assert.equal(read.getSnapshot(), before);
});
test('simultaneous refresh requests share one provider call and one promise', async () => {
  const read = new ReadResource(); const gate = deferred(); let calls = 0;
  const loader = () => { calls++; return gate.promise; };
  const first = read.load(loader); const second = read.load(loader);
  assert.equal(first, second); assert.equal(read.getSnapshot().status, 'loading');
  await tick(); assert.equal(calls, 1); gate.resolve(['same']); await first;
  assert.deepEqual(read.getSnapshot().data, ['same']); assert.equal(read.getSnapshot().status, 'ready');
});
test('cancel before provider invocation performs no provider work', async () => {
  const read = new ReadResource(); let called = false;
  const pending = read.load(async () => { called = true; return 1; });
  read.cancel(); await pending;
  assert.equal(called, false); assert.equal(read.getSnapshot().status, 'cancelled');
});
test('late result from provider ignoring AbortSignal cannot replace a newer result', async () => {
  const read = new ReadResource(); const old = deferred(); let signal;
  const pending = read.load((current) => { signal = current; return old.promise; });
  await tick(); await read.reload(async () => 'new');
  assert.equal(signal.aborted, true); old.resolve('old'); await pending;
  assert.equal(read.getSnapshot().data, 'new');
});
test('late provider failure cannot overwrite current success', async () => {
  const read = new ReadResource(); const old = deferred();
  const pending = read.load(() => old.promise); await tick();
  await read.reload(async () => 'current'); old.reject(new Error('old failure')); await pending;
  assert.equal(read.getSnapshot().status, 'ready'); assert.equal(read.getSnapshot().error, null);
});
test('failed refresh retains exact previous data and observation time', async () => {
  const read = new ReadResource(); const body = { rows: [] };
  await read.load(async () => body); const observedAt = read.getSnapshot().updatedAt;
  const gate = deferred(); const pending = read.load(() => gate.promise);
  assert.equal(read.getSnapshot().status, 'refreshing'); await tick(); gate.reject(new Error('offline')); await pending;
  assert.equal(read.getSnapshot().status, 'failed'); assert.equal(read.getSnapshot().data, body);
  assert.equal(read.getSnapshot().updatedAt, observedAt); assert.equal(read.getSnapshot().error.message, 'offline');
});
test('successful empty and false/zero bodies remain successful data, not missing state', async () => {
  for (const body of [[], 0, false, null, '']) {
    const read = new ReadResource(); await read.load(async () => body);
    assert.equal(read.getSnapshot().status, 'ready'); assert.equal(read.getSnapshot().data, body);
    assert.equal(typeof read.getSnapshot().updatedAt, 'number');
  }
});
test('synchronous provider exception releases the request for retry', async () => {
  const read = new ReadResource(); await read.load(() => { throw new Error('invalid'); });
  assert.equal(read.getSnapshot().status, 'failed'); await read.load(async () => 7);
  assert.equal(read.getSnapshot().data, 7);
});
test('new scope is empty immediately while old scope is pending', async () => {
  const a = new ReadResource(); const b = new ReadResource();
  await a.load(async () => 'tenant A'); assert.equal(b.getSnapshot().data, undefined);
  assert.equal(b.getSnapshot().status, 'idle');
});
test('subscribers receive transitions and unsubscribe cleanly', async () => {
  const read = new ReadResource(); const states = [];
  const unsubscribe = read.subscribe(() => states.push(read.getSnapshot().status));
  await read.load(async () => 1); unsubscribe(); await read.load(async () => 2);
  assert.deepEqual(states, ['loading', 'ready']);
});
test('reentrant loading notification cannot start another request', async () => {
  const read = new ReadResource(); let calls = 0;
  const loader = async () => ++calls;
  read.subscribe(() => { if (read.getSnapshot().status === 'loading') void read.load(loader); });
  await read.load(loader); assert.equal(calls, 1);
});
test('stopping a refresh retains its last successful body', async () => {
  const read = new ReadResource(); await read.load(async () => 'retained');
  const pending = read.load(async () => 'late'); read.cancel(); await pending;
  assert.equal(read.getSnapshot().status, 'cancelled'); assert.equal(read.getSnapshot().data, 'retained');
});

// Tests run serially: each substituted fetch is restored even when an assertion fails.
async function withFetch(fetcher, exercise) {
  const original = globalThis.fetch;
  const previousWindow = globalThis.window;
  const previousConsoleError = console.error;
  const reports = [];
  globalThis.window = { location: { origin: 'https://test.laplace.invalid', pathname: '/transport-test' } };
  console.error = () => {};
  globalThis.fetch = async (path, init) => {
    if (path === '/diagnostics/client') {
      reports.push(JSON.parse(init.body));
      return new Response(null, { status: 204 });
    }
    return fetcher(path, init);
  };
  try { await exercise(reports); }
  finally { globalThis.fetch = original; globalThis.window = previousWindow; console.error = previousConsoleError; }
}
test('all JSON transports forward AbortSignal and declared request scope', async () => {
  const caller = new AbortController(); const { signal } = caller; const calls = [];
  await withFetch(async (path, init) => { calls.push({ path, init }); return Response.json({ ok: true }); }, async () => {
    const opts = { signal, tenant: 'A', quoteId: 'Q', session: 'S', operatorToken: 'protected' };
    await apiGet('/read', opts); await apiPost('/write', { text: ' King ' }, opts); await apiPutText('/config', ' { "a":1 }\n', opts);
  });
  assert.equal(calls.length, 3);
  for (const { init } of calls) assert.equal(init.signal.aborted, false);
  caller.abort(new Error('caller cancelled'));
  for (const { init } of calls) {
    assert.equal(init.signal.aborted, true);
    assert.equal(init.signal.reason, signal.reason); assert.equal(new Headers(init.headers).get('X-Laplace-Tenant'), 'A');
    assert.equal(new Headers(init.headers).get('X-Laplace-Quote-Id'), 'Q');
  }
  assert.equal(calls[1].init.body, '{"text":" King "}'); assert.equal(calls[2].init.body, ' { "a":1 }\n');
});
test('deadlines reach requests with and without independent caller signals', async () => {
  const caller = new AbortController();
  const signals = [];
  await withFetch(async (_, init) => { signals.push(init.signal); return Response.json({}); }, async () => {
    await apiFetch('/read', {}, 1);
    await apiFetch('/read', { signal: caller.signal }, 1);
    await new Promise(resolve => setTimeout(resolve, 20));
  });
  assert.equal(signals.length, 2);
  for (const signal of signals) {
    assert.equal(signal.aborted, true);
    assert.equal(signal.reason.name, 'TimeoutError');
  }
  assert.equal(caller.signal.aborted, false);
});
test('204 is a completed no-body response rather than a JSON parsing failure', async () => {
  await withFetch(async () => new Response(null, { status: 204 }), async () => assert.equal(await apiPost('/write', {}), undefined));
});
test('Problem Details and request identifier survive transport errors', async () => {
  await withFetch(async () => Response.json({ detail: 'A required field is missing.' }, { status: 400, headers: { 'x-request-id': 'receipt-1' } }), async () => {
    await assert.rejects(apiGet('/bad'), (error) => error instanceof ApiError && error.status === 400 && error.requestId === 'receipt-1' && error.message.includes('A required field is missing.'));
  });
});
test('transport failure reaches the production diagnostic reporter with correlation and a path without query data', async () => {
  await withFetch(async () => Response.json({ error: { message: 'Query failed.' } }, {
    status: 500, headers: { 'x-correlation-id': 'read-failure-123' },
  }), async (reports) => {
    await assert.rejects(apiGet('/v1/read?private=value'), ApiError);
    assert.equal(reports.length, 1);
    assert.equal(reports[0].requestId, 'read-failure-123');
    assert.equal(reports[0].path, '/v1/read');
    assert.equal(reports[0].status, 500);
  });
});
test('malformed 402 body is an ApiError, not a secondary TypeError', async () => {
  await withFetch(async () => Response.json({ unrelated: true }, { status: 402 }), async () => {
    await assert.rejects(apiGet('/bad'), (error) => error instanceof ApiError && error.status === 402);
  });
});
test('documented payment error preserves its typed payload', async () => {
  await withFetch(async () => Response.json({ error: { message: 'A quote is required.' } }, { status: 402 }), async () => {
    await assert.rejects(apiGet('/quote'), (error) => error instanceof PaymentRequiredError && error.message === 'A quote is required.');
  });
});
test('network and write failure are never silently retried', async () => {
  let calls = 0;
  await withFetch(async () => { calls++; throw new Error('network down'); }, async () => {
    await assert.rejects(apiPost('/write', {}), /network down/);
  });
  assert.equal(calls, 1);
});

test('a failed shared GET releases its key and a later read can recover', async () => {
  let calls = 0;
  const gate = deferred();
  await withFetch(async () => {
    calls++;
    if (calls === 1) return gate.promise;
    return Response.json({ recovered: true });
  }, async () => {
    const first = apiGet('/recover');
    const second = apiGet('/recover');
    assert.equal(first, second);
    const failed = assert.rejects(first, (error) => error instanceof ApiError && error.status === 503);
    gate.resolve(Response.json({ error: { message: 'temporarily unavailable' } }, { status: 503 }));
    await failed;
    assert.deepEqual(await apiGet('/recover'), { recovered: true });
    assert.equal(calls, 2);
    // Let any rejected cleanup promise reach Node's unhandled-rejection check.
    await new Promise((resolve) => setImmediate(resolve));
  });
});

const { operationArguments, initialOperationDraft } = await load('../src/ui/lib/operationFields.ts');
test('operation fields preserve exact scalar integers, whitespace and JSON digits', () => {
  const parameters = [{ name: 'p_id', type: 'bigint', optional: false }, { name: 'p_text', type: 'text', optional: false }, { name: 'p_json', type: 'jsonb', optional: false }];
  const args = operationArguments(parameters, {
    p_id: { mode: 'value', value: '9223372036854775807' }, p_text: { mode: 'value', value: ' King ' },
    p_json: { mode: 'value', value: '{"x":12345678901234567890,"n":0.12345678901234567890}' },
  });
  assert.equal(args.p_id, '9223372036854775807'); assert.equal(args.p_text, ' King ');
  assert.equal(args.p_json, '{"x":12345678901234567890,"n":0.12345678901234567890}');
});
test('operation fields distinguish omitted default, explicit NULL and empty text', () => {
  const parameters = ['default', 'null', 'empty'].map((name) => ({ name, type: 'text', optional: true }));
  const draft = initialOperationDraft(parameters); draft.null.mode = 'null'; draft.empty.mode = 'value';
  const args = operationArguments(parameters, draft);
  assert.equal('default' in args, false); assert.equal(args.null, null); assert.equal(args.empty, '');
});
test('array fields preserve quoted elements, null and wide digits without numeric coercion', () => {
  const parameters = [{ name: 'p_values', type: 'text[]', optional: false }];
  const args = operationArguments(parameters, { p_values: { mode: 'value', value: '["a,b",null,"NULL","9223372036854775807"]' } });
  assert.deepEqual(args.p_values, ['a,b', null, 'NULL', '9223372036854775807']);
  assert.throws(() => operationArguments(parameters, { p_values: { mode: 'value', value: '[9223372036854775807]' } }), /Quote numeric/);
});
test('raw JSON transport retains every authored numeric literal', async () => {
  const body = '{"name":"ops.example","args":{"id":9223372036854775807,"n":0.12345678901234567890},"max_rows":0}';
  await withFetch(async (_path, init) => { assert.equal(init.body, body); return Response.json({ rows: [] }); }, async () => {
    await apiPostJson('/v1/op', body);
  });
});
