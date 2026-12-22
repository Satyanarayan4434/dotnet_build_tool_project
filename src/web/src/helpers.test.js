import assert from 'node:assert/strict';
import test from 'node:test';
import {
  defaultReasonForMode,
  formatMoney,
  formatQty,
  formatSignedQty,
  previewAdjustedQuantity,
  statusLabel,
} from './helpers.js';

test('formatMoney formats USD with two decimals', () => {
  assert.equal(formatMoney(16.5), '$16.50');
  assert.equal(formatMoney(0), '$0.00');
});

test('formatQty and formatSignedQty include unit cleanly', () => {
  assert.equal(formatQty(18.5, 'kg'), '18.5 kg');
  assert.equal(formatSignedQty(4, 'L'), '+4 L');
  assert.equal(formatSignedQty(-2.25, 'kg'), '-2.25 kg');
});

test('statusLabel maps API codes', () => {
  assert.equal(statusLabel('ok'), 'In Stock');
  assert.equal(statusLabel('low'), 'Low Stock');
  assert.equal(statusLabel('out'), 'Out of Stock');
});

test('previewAdjustedQuantity avoids float drift and rejects bad inputs', () => {
  assert.equal(previewAdjustedQuantity(0.1, 'in', '0.2'), 0.3);
  assert.equal(previewAdjustedQuantity(5, 'out', '1.75'), 3.25);
  assert.equal(previewAdjustedQuantity(5, 'set', '12'), 12);
  assert.equal(previewAdjustedQuantity(5, 'out', ''), null);
  assert.equal(previewAdjustedQuantity(5, 'in', '-3'), null);
});

test('defaultReasonForMode matches mode', () => {
  assert.equal(defaultReasonForMode('in'), 'Restock');
  assert.equal(defaultReasonForMode('out'), 'Used');
  assert.equal(defaultReasonForMode('set'), 'Adjustment');
});
