(() => {
  // Auto-dismiss success toast
  const toast = document.querySelector('[data-toast]');
  if (toast) setTimeout(() => toast.remove(), 3500);

  // Close server-driven dialog on Escape or backdrop click
  const backdrop = document.querySelector('[data-modal]');
  if (backdrop) {
    const closeUrl = backdrop.getAttribute('data-close-url');
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && closeUrl) window.location.assign(closeUrl);
    });
    backdrop.addEventListener('mousedown', (e) => {
      if (e.target === backdrop && closeUrl) window.location.assign(closeUrl);
    });
  }

  // Live preview + default reason switching inside the Adjust Stock dialog
  const form = document.querySelector('[data-adjust-form]');
  if (!form) return;

  const current = Number(form.getAttribute('data-current')) || 0;
  const unit = form.getAttribute('data-unit') || '';
  const amountInput = form.querySelector('input[name="Adjust.Amount"]');
  const amountLabel = form.querySelector('[data-amount-label]');
  const reasonSelect = form.querySelector('[data-reason]');
  const preview = form.querySelector('[data-preview]');
  const modeInputs = form.querySelectorAll('input[name="Adjust.Mode"]');

  const currentMode = () => form.querySelector('input[name="Adjust.Mode"]:checked')?.value || 'in';

  const updatePreview = () => {
    const mode = currentMode();
    const raw = amountInput.value;
    amountLabel.textContent = mode === 'set' ? `New Count (${unit})` : `Amount (${unit})`;
    amountInput.min = mode === 'set' ? '0' : '0.001';

    const amt = Number(raw);
    if (raw === '' || !Number.isFinite(amt) || amt < 0) {
      preview.textContent = '';
      preview.className = '';
      return;
    }

    const next = mode === 'in'
      ? Math.round((current + amt) * 1000) / 1000
      : mode === 'out'
        ? Math.round((current - amt) * 1000) / 1000
        : Math.round(amt * 1000) / 1000;

    preview.textContent = `→ New: ${next} ${unit}`;
    preview.className = next < 0 ? 'neg strong' : 'pos strong';
  };

  modeInputs.forEach((input) => {
    input.addEventListener('change', () => {
      const m = input.value;
      reasonSelect.value = m === 'in' ? 'Restock' : m === 'out' ? 'Used' : 'Adjustment';
      updatePreview();
    });
  });

  amountInput.addEventListener('input', updatePreview);
  updatePreview();
})();
