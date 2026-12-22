import { DestroyRef, Injectable, inject } from '@angular/core';
import { NavigationEnd, NavigationStart, Router } from '@angular/router';
import { pathOf } from './workspace';

/** Скільки чекаємо, поки список дозавантажиться до потрібної висоти. */
const RESTORE_MS = 1500;

/**
 * Прокрутка сторінок. Вміст прокручується всередині оболонки, тож вбудоване відновлення роутера не діє: нова сторінка
 * починається згори, а «Назад», «Вперед» і повернення на відкриту картку — з того місця, де її залишили.
 */
@Injectable({ providedIn: 'root' })
export class ScrollMemory {
  private readonly router = inject(Router);
  private readonly tops = new Map<string, number>();

  attach(main: HTMLElement, destroy: DestroyRef): void {
    let from = pathOf(this.router.url);
    let timer: ReturnType<typeof setInterval> | null = null;
    const stop = () => { if (timer) { clearInterval(timer); timer = null; } };
    const sub = this.router.events.subscribe((e) => {
      if (e instanceof NavigationStart) {
        if (pathOf(e.url) !== from) this.tops.set(from, main.scrollTop);
      } else if (e instanceof NavigationEnd) {
        const path = pathOf(e.urlAfterRedirects);
        if (path === from) return;
        from = path;
        stop();
        const top = this.tops.get(path) ?? 0;
        main.scrollTop = top;
        if (main.scrollTop >= top) return;
        const until = Date.now() + RESTORE_MS;
        timer = setInterval(() => {
          main.scrollTop = top;
          if (main.scrollTop >= top || Date.now() > until) stop();
        }, 50);
      }
    });
    // Людина почала прокручувати сама: не заважаємо.
    main.addEventListener('wheel', stop, { passive: true });
    destroy.onDestroy(() => { stop(); sub.unsubscribe(); main.removeEventListener('wheel', stop); });
  }
}
