import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { IsActiveMatchOptions, RouterLink, RouterLinkActive } from '@angular/router';
import { AuthService } from './auth/auth.service';

export interface SectionPage { key: string; url: string; label: string; perms: readonly string[] }

/** Сторінки одного розділу вкладками під заголовком: видно, де ви, і будь-яка сусідня — за один клік. Одну сторінку вкладкою не показуємо. */
@Component({
  selector: 'app-section-nav',
  imports: [RouterLink, RouterLinkActive],
  template: `
    @if (pages().length > 1) {
      <nav [attr.aria-label]="label()">
        @for (p of pages(); track p.key) {
          <a [routerLink]="p.url" [class.on]="current() === p.key" [attr.aria-current]="current() === p.key ? 'page' : null" routerLinkActive="on" ariaCurrentWhenActive="page"
             [routerLinkActiveOptions]="match" [attr.data-test]="testPrefix() + p.key">{{ p.label }}</a>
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
  /** Фільтри й вигляд в адресі не знімають підсвічування. */
  protected readonly match: IsActiveMatchOptions = { paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' };
}

/** Лише сторінки, які людині дозволені (потрібне будь-яке з прав). Викликати в контексті інʼєкції. */
export function allowedPages<T extends { perms: readonly string[] }>(pages: readonly T[]): T[] {
  const auth = inject(AuthService);
  return pages.filter((p) => p.perms.some((x) => auth.hasPermission(x)));
}
