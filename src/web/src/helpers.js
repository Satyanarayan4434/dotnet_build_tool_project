export const CATEGORIES = ['Beans', 'Dairy', 'Syrups', 'Pastries', 'Tea', 'Packaging', 'Other'];
export const UNITS = ['kg', 'g', 'L', 'mL', 'pcs', 'box', 'bag'];
export const ADJUST_REASONS = ['Restock', 'Used', 'Waste', 'Adjustment'];

export function formatMoney(value) {
  return new Intl.NumberFormat('en-US', {
    style: 'currency',
    currency: 'USD',
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(Number(value) || 0);
}

export function formatQty(value, unit) {
  const num = Number(value) || 0;
  const formatted = new Intl.NumberFormat('en-US', {
    maximumFractionDigits: 3,
  }).format(num);
  return unit ? `${formatted} ${unit}` : formatted;
}

export function formatSignedQty(delta, unit) {
  const num = Number(delta) || 0;
  const prefix = num > 0 ? '+' : '';
  return `${prefix}${formatQty(num, unit)}`;
}

export function statusLabel(status) {
  if (status === 'out') return 'Out of Stock';
  if (status === 'low') return 'Low Stock';
  return 'In Stock';
}

export function previewAdjustedQuantity(currentQty, mode, rawAmount) {
  const current = Number(currentQty) || 0;
  const amount = Number(rawAmount);
  if (rawAmount === '' || !Number.isFinite(amount) || amount < 0) return null;
  if (mode === 'in') return Math.round((current + amount) * 1000) / 1000;
  if (mode === 'out') return Math.round((current - amount) * 1000) / 1000;
  if (mode === 'set') return Math.round(amount * 1000) / 1000;
  return null;
}

export function defaultReasonForMode(mode) {
  if (mode === 'in') return 'Restock';
  if (mode === 'out') return 'Used';
  return 'Adjustment';
}

export function formatTimestamp(iso) {
  if (!iso) return '—';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return '—';
  return new Intl.DateTimeFormat('en-US', {
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  }).format(date);
}
