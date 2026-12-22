async function request(path, options = {}) {
  const res = await fetch(path, {
    headers: { 'Content-Type': 'application/json', ...(options.headers || {}) },
    ...options,
  });

  if (res.status === 204) return null;

  let body = null;
  const text = await res.text();
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = { error: text };
    }
  }

  if (!res.ok) {
    throw new Error(body?.error || `Request failed (${res.status})`);
  }

  return body;
}

export const api = {
  health: () => request('/health'),
  summary: () => request('/api/items/summary'),
  listItems: ({ search = '', category = '', status = '' } = {}) => {
    const params = new URLSearchParams();
    if (search.trim()) params.set('search', search.trim());
    if (category) params.set('category', category);
    if (status) params.set('status', status);
    const qs = params.toString();
    return request(`/api/items${qs ? `?${qs}` : ''}`);
  },
  createItem: (payload) =>
    request('/api/items', { method: 'POST', body: JSON.stringify(payload) }),
  updateItem: (id, payload) =>
    request(`/api/items/${encodeURIComponent(id)}`, { method: 'PUT', body: JSON.stringify(payload) }),
  adjustStock: (id, payload) =>
    request(`/api/items/${encodeURIComponent(id)}/adjust`, { method: 'POST', body: JSON.stringify(payload) }),
  deleteItem: (id) =>
    request(`/api/items/${encodeURIComponent(id)}`, { method: 'DELETE' }),
  listMovements: (limit = 50) =>
    request(`/api/movements?limit=${encodeURIComponent(limit)}`),
};
