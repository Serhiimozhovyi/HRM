import { DestroyRef, Injectable, inject } from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { Title } from '@angular/platform-browser';
import { Workspace, isPrivate } from './workspace';

/**
 * Заголовок сторінки (h1) стає назвою вкладки браузера й вкладки картки. Сторінки самі нічого не повідомляють:
 * стежимо за вмістом, бо заголовок картки з'являється після завантаження даних.
 */
@Injectable({ providedIn: 'root' })
export class PageTitle {
  private readonly title = inject(Title);
  private readonly workspace = inject(Workspace);
  private readonly win = inject(DOCUMENT).defaultView;
  private queued = false;

  watch(root: HTMLElement, destroy: DestroyRef): void {
    if (!this.win?.MutationObserver) return;
    const read = () => {
      this.queued = false;
      const path = this.workspace.current();
      const h1 = isPrivate(path) ? '' : (root.querySelector('h1')?.textContent ?? '').trim();
      this.title.setTitle(h1 ? `${h1} · AgriChain HRM` : 'AgriChain HRM');
      // Недоступна картка не має h1: вкладка бере назву порожнього стану, а не лишається «Завантаження…».
      const name = h1 || (isPrivate(path) ? '' : (root.querySelector('ui-empty-state h3')?.textContent ?? '').trim());
      if (name) this.workspace.titled(path, name);
    };
    const queue = () => { if (!this.queued) { this.queued = true; setTimeout(read, 60); } };
    const mo = new this.win.MutationObserver(queue);
    mo.observe(root, { childList: true, subtree: true, characterData: true });
    destroy.onDestroy(() => mo.disconnect());
    queue();
  }
}
