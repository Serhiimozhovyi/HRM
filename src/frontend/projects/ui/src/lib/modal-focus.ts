/**
 * Чи клавіша «загубилася»: фокус упав на `body`, бо кнопку, яку натиснули, вимкнено або прибрано, а вікно `panel` — верхнє з відкритих.
 * Тоді фокус повертається у вікно, і воно саме обробляє клавішу (Esc закриває, Tab іде вмістом далі).
 */
export function reclaimFocus(panel: HTMLElement, e: KeyboardEvent): boolean {
  const doc = panel.ownerDocument;
  if (e.target !== doc.body && e.target !== doc.documentElement) return false;
  if (doc.activeElement && doc.activeElement !== doc.body) return false;
  const open = doc.querySelectorAll('[aria-modal="true"]');
  if (open[open.length - 1] !== panel) return false;
  panel.focus({ preventScroll: true });
  return true;
}
