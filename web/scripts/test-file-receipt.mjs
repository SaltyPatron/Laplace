import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { firstDifference, verifyReadback } from '../src/data/content.ts';

function sample(n) {
  const bytes = Uint8Array.of(0, 255, n).buffer;
  const receipt = {
    path: 'same.bin', file_id: String(n).repeat(32), content_id: String(n + 2).repeat(32),
    source_id: 'a'.repeat(32), metadata_id: 'b'.repeat(32), bytes: bytes.byteLength,
    sha256: createHash('sha256').update(new Uint8Array(bytes)).digest('hex'),
    file_decomposition: 'content-path-v1',
  };
  return { bytes, receipt };
}

const a = sample(1), b = sample(2);
for (const [original, other] of [[a,b],[b,a]]) {
  const {receipt, bytes} = original;
  await verifyReadback(receipt, {...receipt, text: null}, bytes);
  const native = {...receipt,file_decomposition:'native-metadata-content-v1'};
  await verifyReadback(native, {...native,receipt:native}, bytes);
  await assert.rejects(verifyReadback(native, {...native,receipt}, bytes), /disagree/);
  const signal = new AbortController().signal;
  assert.equal(await firstDifference(new Blob([bytes]), bytes, signal), null);
  assert.equal(await firstDifference(new Blob([other.bytes]), bytes, signal), 2);
  assert.equal(await firstDifference(new Blob([bytes,'!']), bytes, signal), 3);
  const prefix = new Uint8Array(262144);
  assert.equal(await firstDifference(new Blob([prefix,other.bytes]), await new Blob([prefix,bytes]).arrayBuffer(), signal), 262146);
  await assert.rejects(verifyReadback(receipt, other.receipt, bytes), /IDs/);
  await assert.rejects(verifyReadback(receipt, receipt, other.bytes), /digest/);
  await assert.rejects(verifyReadback(receipt, receipt, new ArrayBuffer(0)), /length/);
  await assert.rejects(verifyReadback({...receipt, file_decomposition: 'unknown'}, receipt, bytes), /Unsupported/);
}
console.log('File receipt checks passed');
