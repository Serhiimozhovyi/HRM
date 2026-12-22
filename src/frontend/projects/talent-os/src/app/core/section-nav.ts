import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { filter, map } from 'rxjs';
import { AuthService } from './auth/auth.service';

export interface SectionPage {
  key: string; url: string; label: string;
  /** Потрібне будь-яке з прав. */
  perms: readonly string[];
  /** З будь-яким із цих прав сторінку не показуємо: до неї веде інша вкладка. */
  unless?: readonly string[];
}

const pathOf = (url: string): string => url.split(/[?#]/)[0];

/** Сторінки одного розділу вкладками під заголовком: видно, де ви, і будь-яка сусідня — за один клік. Одну сторінку вкладкою не показуємо. */
@Component({
  selector: 'app-section-nav',
  imports: [RouterLink],
  template: `
    @if (pages().length > 1) {
      <nav [attr.aria-label]="label()">
        @for (p of pages(); track p.key) {
          <a [routerLink]="p.url" [class.on]="active() === p.key" [attr.aria-current]="active() === p.key ? 'page' : null" [attr.data-test]="testPrefix() + p.key">{{ p.label }}</a>
        }
      </nav>
    }
  `,
  styles: `
    nav { display: flex; gap: 4px; flex-wrap: wrap; border-bottom: 1px solid var(--ui-line); margin: -4px 0 16px; }
    a { padding: 8px 12px; margin-bottom: -1px; font: 500 13px var(--ui-sans); color: var(--ui-mute); border-bottom: 2px solid transparent; text-decoration: none; border-radius: 6px 6px 0 0; }
    a:hover { color: var(--ui-ink); }
    a.on { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SectionNav {
  readonly pages = input.required<readonly SectionPage[]>();
  readonly label = input.required<string>();
  readonly testPrefix = input('nav-');
  /** Вкладка сторінки, адреса якої не збігається з адресою вкладки. */
  readonly current = input<string | null>(null);
  private readonly router = inject(Router);
  /** Фільтри й вигляд в адресі не знімають підсвічування. */
  private readonly path = toSignal(
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), map((e) => pathOf(e.urlAfterRedirects))), { initialValue: pathOf(this.router.url) });
  protected readonly active = computed(() => {
    const pages = this.pages();
    return (pages.find((p) => p.key === this.current()) ?? pages.find((p) => p.url === this.path()))?.key ?? null;
  });
}

/** Лише сторінки, які людині дозволені. Викликати в контексті інʼєкції. */
export function allowedPages<T extends Pick<SectionPage, 'perms' | 'unless'>>(pages: readonly T[]): T[] {
  const auth = inject(AuthService);
  const any = (perms?: readonly string[]): boolean => !!perms?.some((x) => auth.hasPermission(x));
  return pages.filter((p) => any(p.perms) && !any(p.unless));
}
