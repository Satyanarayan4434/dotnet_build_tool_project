import { useCallback, useEffect, useState } from 'react';
import { api } from './api.js';
import {
  ADJUST_REASONS,
  CATEGORIES,
  UNITS,
  defaultReasonForMode,
  formatMoney,
  formatQty,
  formatSignedQty,
  formatTimestamp,
  previewAdjustedQuantity,
  statusLabel,
} from './helpers.js';

const EMPTY_FORM = {
  sku: '',
  name: '',
  category: 'Beans',
  unit: 'kg',
  quantity: '0',
  reorderLevel: '5',
  unitPrice: '0',
  supplier: '',
};

function Modal({ title, onClose, children }) {
  useEffect(() => {
    const onKey = (e) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return (
    <div className="modal-backdrop" role="presentation" onMouseDown={onClose}>
      <div
        className="modal"
        role="dialog"
        aria-modal="true"
        aria-label={title}
        onMouseDown={(e) => e.stopPropagation()}
      >
        <div className="modal-header">
          <h2>{title}</h2>
          <button type="button" className="icon-btn" onClick={onClose} aria-label="Close dialog">
            ×
          </button>
        </div>
        {children}
      </div>
    </div>
  );
}

export default function App() {
  const [tab, setTab] = useState('inventory');
  const [dbHealthy, setDbHealthy] = useState(null);
  const [summary, setSummary] = useState({
    totalItems: 0,
    inStockCount: 0,
    lowStockCount: 0,
    outOfStockCount: 0,
    totalValue: 0,
  });
  const [items, setItems] = useState([]);
  const [movements, setMovements] = useState([]);
  const [search, setSearch] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [categoryFilter, setCategoryFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [toast, setToast] = useState('');

  // Modal state
  const [itemModal, setItemModal] = useState(null); // { mode: 'create'|'edit', id?: string }
  const [form, setForm] = useState(EMPTY_FORM);
  const [formError, setFormError] = useState('');
  const [saving, setSaving] = useState(false);

  const [adjustTarget, setAdjustTarget] = useState(null);
  const [adjustMode, setAdjustMode] = useState('in');
  const [adjustAmount, setAdjustAmount] = useState('');
  const [adjustReason, setAdjustReason] = useState('Restock');
  const [adjustNote, setAdjustNote] = useState('');
  const [adjustError, setAdjustError] = useState('');

  const [deleteTarget, setDeleteTarget] = useState(null);

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedSearch(search), 200);
    return () => clearTimeout(timer);
  }, [search]);

  useEffect(() => {
    if (!toast) return undefined;
    const timer = setTimeout(() => setToast(''), 3200);
    return () => clearTimeout(timer);
  }, [toast]);

  const loadData = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const [healthRes, summaryRes, itemsRes, movementsRes] = await Promise.allSettled([
        api.health(),
        api.summary(),
        api.listItems({ search: debouncedSearch, category: categoryFilter, status: statusFilter }),
        api.listMovements(50),
      ]);

      setDbHealthy(healthRes.status === 'fulfilled');

      if (summaryRes.status === 'rejected') throw summaryRes.reason;
      if (itemsRes.status === 'rejected') throw itemsRes.reason;

      setSummary(summaryRes.value);
      setItems(itemsRes.value);
      if (movementsRes.status === 'fulfilled') setMovements(movementsRes.value);
    } catch (err) {
      setDbHealthy(false);
      setError(err.message || 'Could not reach the Cafe Stock API.');
    } finally {
      setLoading(false);
    }
  }, [debouncedSearch, categoryFilter, statusFilter]);

  useEffect(() => {
    loadData();
  }, [loadData]);

  const openCreateModal = () => {
    setForm(EMPTY_FORM);
    setFormError('');
    setItemModal({ mode: 'create' });
  };

  const openEditModal = (item) => {
    setForm({
      sku: item.sku,
      name: item.name,
      category: item.category,
      unit: item.unit,
      quantity: String(item.quantity),
      reorderLevel: String(item.reorderLevel),
      unitPrice: String(item.unitPrice),
      supplier: item.supplier || '',
    });
    setFormError('');
    setItemModal({ mode: 'edit', id: item.id });
  };

  const submitItemForm = async (e) => {
    e.preventDefault();
    setFormError('');
    setSaving(true);
    try {
      const reorderLevel = Number(form.reorderLevel);
      const unitPrice = Number(form.unitPrice);
      if (itemModal.mode === 'create') {
        const created = await api.createItem({
          sku: form.sku,
          name: form.name,
          category: form.category,
          unit: form.unit,
          quantity: Number(form.quantity),
          reorderLevel,
          unitPrice,
          supplier: form.supplier,
        });
        setToast(`Added ${created.name} (${created.sku})`);
      } else {
        const updated = await api.updateItem(itemModal.id, {
          name: form.name,
          category: form.category,
          unit: form.unit,
          reorderLevel,
          unitPrice,
          supplier: form.supplier,
        });
        setToast(`Updated ${updated.name}`);
      }
      setItemModal(null);
      await loadData();
    } catch (err) {
      setFormError(err.message);
    } finally {
      setSaving(false);
    }
  };

  const openAdjustModal = (item) => {
    setAdjustTarget(item);
    setAdjustMode('in');
    setAdjustAmount('');
    setAdjustReason('Restock');
    setAdjustNote('');
    setAdjustError('');
  };

  const changeAdjustMode = (nextMode) => {
    setAdjustMode(nextMode);
    setAdjustReason(defaultReasonForMode(nextMode));
    setAdjustError('');
  };

  const submitAdjust = async (e) => {
    e.preventDefault();
    if (!adjustTarget) return;
    setAdjustError('');
    setSaving(true);
    try {
      const updated = await api.adjustStock(adjustTarget.id, {
        mode: adjustMode,
        amount: Number(adjustAmount),
        reason: adjustReason,
        note: adjustNote,
      });
      setToast(`Updated ${updated.name} to ${formatQty(updated.quantity, updated.unit)}`);
      setAdjustTarget(null);
      await loadData();
    } catch (err) {
      setAdjustError(err.message);
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    if (!deleteTarget) return;
    setSaving(true);
    try {
      await api.deleteItem(deleteTarget.id);
      setToast(`Deleted ${deleteTarget.name}`);
      setDeleteTarget(null);
      await loadData();
    } catch (err) {
      setError(err.message);
      setDeleteTarget(null);
    } finally {
      setSaving(false);
    }
  };

  const toggleStatusFilter = (next) => {
    setTab('inventory');
    setStatusFilter((prev) => (prev === next ? '' : next));
  };

  const previewQty = adjustTarget
    ? previewAdjustedQuantity(adjustTarget.quantity, adjustMode, adjustAmount)
    : null;

  return (
    <div className="page">
      <header className="topbar">
        <div className="brand">
          <div className="brand-mark" aria-hidden="true">☕</div>
          <div>
            <h1>BeanLedger</h1>
            <p className="subtitle">Cafe Stock Management</p>
          </div>
        </div>
        <div className="topbar-actions">
          <span className={`db-pill ${dbHealthy === true ? 'ok' : dbHealthy === false ? 'down' : ''}`}>
            <span className="dot" aria-hidden="true" />
            {dbHealthy === true ? 'MongoDB Connected' : dbHealthy === false ? 'DB Offline' : 'Checking...'}
          </span>
          <button type="button" className="btn btn-primary" onClick={openCreateModal}>
            + Add Item
          </button>
        </div>
      </header>

      {toast && (
        <div className="toast" role="status" aria-live="polite">
          {toast}
        </div>
      )}

      <section className="kpi-grid" aria-label="Inventory summary">
        <button
          type="button"
          className={`kpi-card ${statusFilter === '' ? 'active' : ''}`}
          onClick={() => toggleStatusFilter('')}
        >
          <span className="kpi-label">Total Items</span>
          <strong className="kpi-value">{summary.totalItems}</strong>
          <span className="kpi-hint">{summary.inStockCount} healthy</span>
        </button>
        <button
          type="button"
          className={`kpi-card warn ${statusFilter === 'low' ? 'active' : ''}`}
          onClick={() => toggleStatusFilter('low')}
        >
          <span className="kpi-label">Low Stock</span>
          <strong className="kpi-value">{summary.lowStockCount}</strong>
          <span className="kpi-hint">At or below reorder</span>
        </button>
        <button
          type="button"
          className={`kpi-card danger ${statusFilter === 'out' ? 'active' : ''}`}
          onClick={() => toggleStatusFilter('out')}
        >
          <span className="kpi-label">Out of Stock</span>
          <strong className="kpi-value">{summary.outOfStockCount}</strong>
          <span className="kpi-hint">Reorder now</span>
        </button>
        <div className="kpi-card static">
          <span className="kpi-label">Inventory Value</span>
          <strong className="kpi-value">{formatMoney(summary.totalValue)}</strong>
          <span className="kpi-hint">On-hand cost</span>
        </div>
      </section>

      <nav className="tabs" aria-label="Views">
        <button
          type="button"
          className={`tab ${tab === 'inventory' ? 'active' : ''}`}
          onClick={() => setTab('inventory')}
        >
          Inventory ({items.length})
        </button>
        <button
          type="button"
          className={`tab ${tab === 'movements' ? 'active' : ''}`}
          onClick={() => setTab('movements')}
        >
          Movements ({movements.length})
        </button>
      </nav>

      {error && (
        <div className="alert" role="alert">
          <span>{error}</span>
          <button type="button" className="btn btn-sm" onClick={loadData}>Retry</button>
        </div>
      )}

      {tab === 'inventory' ? (
        <section className="card">
          <div className="toolbar">
            <input
              type="search"
              className="input search"
              placeholder="Search name, SKU, or supplier..."
              aria-label="Search inventory"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            <select
              className="input"
              aria-label="Filter by category"
              value={categoryFilter}
              onChange={(e) => setCategoryFilter(e.target.value)}
            >
              <option value="">All Categories</option>
              {CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
            <select
              className="input"
              aria-label="Filter by status"
              value={statusFilter}
              onChange={(e) => setStatusFilter(e.target.value)}
            >
              <option value="">All Statuses</option>
              <option value="ok">In Stock</option>
              <option value="low">Low Stock</option>
              <option value="out">Out of Stock</option>
            </select>
            <button type="button" className="btn" onClick={loadData}>Refresh</button>
          </div>

          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>SKU</th>
                  <th>Item</th>
                  <th>Category</th>
                  <th className="num">On Hand</th>
                  <th className="num">Reorder At</th>
                  <th className="num">Unit Price</th>
                  <th className="num">Value</th>
                  <th>Status</th>
                  <th className="actions-col">Actions</th>
                </tr>
              </thead>
              <tbody>
                {loading ? (
                  <tr><td colSpan={9} className="empty">Loading stock items...</td></tr>
                ) : items.length === 0 ? (
                  <tr>
                    <td colSpan={9} className="empty">
                      No matching items. Adjust filters or click <strong>+ Add Item</strong>.
                    </td>
                  </tr>
                ) : (
                  items.map((item) => (
                    <tr key={item.id}>
                      <td><span className="sku">{item.sku}</span></td>
                      <td>
                        <div className="item-name">{item.name}</div>
                        <div className="item-sub">{item.supplier || 'No supplier'}</div>
                      </td>
                      <td>{item.category}</td>
                      <td className="num strong">{formatQty(item.quantity, item.unit)}</td>
                      <td className="num">{formatQty(item.reorderLevel, item.unit)}</td>
                      <td className="num">{formatMoney(item.unitPrice)}</td>
                      <td className="num">{formatMoney(item.totalValue)}</td>
                      <td>
                        <span className={`badge ${item.status}`}>{statusLabel(item.status)}</span>
                      </td>
                      <td className="actions-col">
                        <div className="row-actions">
                          <button type="button" className="btn btn-sm btn-accent" onClick={() => openAdjustModal(item)}>
                            Adjust
                          </button>
                          <button type="button" className="btn btn-sm" onClick={() => openEditModal(item)}>
                            Edit
                          </button>
                          <button
                            type="button"
                            className="btn btn-sm btn-danger"
                            onClick={() => setDeleteTarget(item)}
                          >
                            Delete
                          </button>
                        </div>
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>
      ) : (
        <section className="card">
          <div className="toolbar">
            <p className="toolbar-title">Recent Stock Movements (latest 50)</p>
            <button type="button" className="btn" onClick={loadData}>Refresh</button>
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Time</th>
                  <th>Item</th>
                  <th>Reason</th>
                  <th className="num">Change</th>
                  <th className="num">Before → After</th>
                  <th>Note</th>
                </tr>
              </thead>
              <tbody>
                {movements.length === 0 ? (
                  <tr><td colSpan={6} className="empty">No stock movements recorded yet.</td></tr>
                ) : (
                  movements.map((m) => (
                    <tr key={m.id}>
                      <td className="nowrap">{formatTimestamp(m.createdAt)}</td>
                      <td>
                        <div className="item-name">{m.itemName}</div>
                        <span className="sku">{m.itemSku}</span>
                      </td>
                      <td><span className="chip">{m.reason}</span></td>
                      <td className={`num strong ${Number(m.delta) >= 0 ? 'pos' : 'neg'}`}>
                        {formatSignedQty(m.delta, m.unit)}
                      </td>
                      <td className="num nowrap">
                        {formatQty(m.previousQuantity, m.unit)} → {formatQty(m.newQuantity, m.unit)}
                      </td>
                      <td className="note-cell">{m.note || '—'}</td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {itemModal && (
        <Modal
          title={itemModal.mode === 'create' ? 'Add Stock Item' : 'Edit Stock Item'}
          onClose={() => setItemModal(null)}
        >
          <form onSubmit={submitItemForm} className="form-grid">
            {formError && <div className="form-error" role="alert">{formError}</div>}

            <label>
              <span>SKU</span>
              <input
                className="input"
                required
                disabled={itemModal.mode === 'edit'}
                maxLength={32}
                placeholder="BEAN-ESP"
                value={form.sku}
                onChange={(e) => setForm({ ...form, sku: e.target.value })}
              />
            </label>

            <label>
              <span>Item Name</span>
              <input
                className="input"
                required
                maxLength={100}
                placeholder="House Espresso Beans"
                value={form.name}
                onChange={(e) => setForm({ ...form, name: e.target.value })}
              />
            </label>

            <label>
              <span>Category</span>
              <select
                className="input"
                value={form.category}
                onChange={(e) => setForm({ ...form, category: e.target.value })}
              >
                {CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}
              </select>
            </label>

            <label>
              <span>Unit</span>
              <select
                className="input"
                value={form.unit}
                onChange={(e) => setForm({ ...form, unit: e.target.value })}
              >
                {UNITS.map((u) => <option key={u} value={u}>{u}</option>)}
              </select>
            </label>

            {itemModal.mode === 'create' && (
              <label>
                <span>Opening Quantity</span>
                <input
                  className="input"
                  type="number"
                  min="0"
                  max="1000000"
                  step="any"
                  required
                  value={form.quantity}
                  onChange={(e) => setForm({ ...form, quantity: e.target.value })}
                />
              </label>
            )}

            <label>
              <span>Reorder Level</span>
              <input
                className="input"
                type="number"
                min="0"
                max="1000000"
                step="any"
                required
                value={form.reorderLevel}
                onChange={(e) => setForm({ ...form, reorderLevel: e.target.value })}
              />
            </label>

            <label>
              <span>Unit Price (USD)</span>
              <input
                className="input"
                type="number"
                min="0"
                max="1000000"
                step="0.01"
                required
                value={form.unitPrice}
                onChange={(e) => setForm({ ...form, unitPrice: e.target.value })}
              />
            </label>

            <label className="full">
              <span>Supplier</span>
              <input
                className="input"
                maxLength={100}
                placeholder="RoastCraft Co."
                value={form.supplier}
                onChange={(e) => setForm({ ...form, supplier: e.target.value })}
              />
            </label>

            <div className="modal-footer full">
              <button type="button" className="btn" onClick={() => setItemModal(null)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={saving}>
                {saving ? 'Saving...' : itemModal.mode === 'create' ? 'Create Item' : 'Save Changes'}
              </button>
            </div>
          </form>
        </Modal>
      )}

      {adjustTarget && (
        <Modal title={`Adjust Stock — ${adjustTarget.name}`} onClose={() => setAdjustTarget(null)}>
          <form onSubmit={submitAdjust} className="form-grid">
            {adjustError && <div className="form-error" role="alert">{adjustError}</div>}

            <div className="segmented full" role="group" aria-label="Adjustment mode">
              {[
                ['in', 'Stock In (+)'],
                ['out', 'Stock Out (-)'],
                ['set', 'Set Count (=)'],
              ].map(([value, label]) => (
                <button
                  key={value}
                  type="button"
                  className={adjustMode === value ? 'active' : ''}
                  onClick={() => changeAdjustMode(value)}
                >
                  {label}
                </button>
              ))}
            </div>

            <div className="preview-box full">
              <span>Current: <strong>{formatQty(adjustTarget.quantity, adjustTarget.unit)}</strong></span>
              {previewQty !== null && (
                <span className={previewQty < 0 ? 'neg' : 'pos'}>
                  → New: <strong>{formatQty(previewQty, adjustTarget.unit)}</strong>
                </span>
              )}
            </div>

            <label>
              <span>{adjustMode === 'set' ? `New Count (${adjustTarget.unit})` : `Amount (${adjustTarget.unit})`}</span>
              <input
                className="input"
                type="number"
                min={adjustMode === 'set' ? '0' : '0.001'}
                max="1000000"
                step="any"
                required
                autoFocus
                value={adjustAmount}
                onChange={(e) => setAdjustAmount(e.target.value)}
              />
            </label>

            <label>
              <span>Reason</span>
              <select
                className="input"
                value={adjustReason}
                onChange={(e) => setAdjustReason(e.target.value)}
              >
                {ADJUST_REASONS.map((r) => <option key={r} value={r}>{r}</option>)}
              </select>
            </label>

            <label className="full">
              <span>Note (optional)</span>
              <input
                className="input"
                maxLength={240}
                placeholder="e.g. Morning delivery invoice #1042"
                value={adjustNote}
                onChange={(e) => setAdjustNote(e.target.value)}
              />
            </label>

            <div className="modal-footer full">
              <button type="button" className="btn" onClick={() => setAdjustTarget(null)}>Cancel</button>
              <button type="submit" className="btn btn-primary" disabled={saving}>
                {saving ? 'Updating...' : 'Apply Adjustment'}
              </button>
            </div>
          </form>
        </Modal>
      )}

      {deleteTarget && (
        <Modal title="Delete Stock Item" onClose={() => setDeleteTarget(null)}>
          <p className="confirm-text">
            Remove <strong>{deleteTarget.name}</strong> (<span className="sku">{deleteTarget.sku}</span>) from inventory?
            Past movement logs will be kept for audit history.
          </p>
          <div className="modal-footer">
            <button type="button" className="btn" onClick={() => setDeleteTarget(null)}>Cancel</button>
            <button type="button" className="btn btn-danger-solid" disabled={saving} onClick={confirmDelete}>
              {saving ? 'Deleting...' : 'Delete Item'}
            </button>
          </div>
        </Modal>
      )}
    </div>
  );
}
