import { ChangeDetectionStrategy, Component, ElementRef, computed, inject, input, output, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { filter, map } from 'rxjs';
import { UiIcon } from '../icon/icon';
import type { UiIconName } from '../icon/icons';
import { UiToastHost } from '../toast/toast';

export interface UiNavItem {
  /** Сталий ідентифікатор (обране, згортання); без нього пункт не можна додати в обране. */
  key?: string;
  label: string;
  icon: UiIconName;
  link: string;
  /** Лічильник праворуч (наприклад, кількість вхідних); 0 і порожнє не показуються. */
  badge?: number | null;
  /** Підказка з клавішами, напр. «G потім V». */
  hint?: string;
}

export interface UiNavGroup {
  key?: string;
  label: string;
  items: UiNavItem[];
}

const pathOf = (url: string): string => url.split(/[?#]/)[0] || '/';

/** Оболонка: бічне меню з групами модулів (згортається до смужки іконок) і «вставна» панель вмісту. */
/** Адреса пункту меню для сторінки без власного пункту; решту адрес повертає як є. */
export function aliased(path: string, aliases: Readonly<Record<string, string>>): string {
  const from = Object.keys(aliases).find((a) => path === a || path.startsWith(`${a}/`));
  return from ? aliases[from] : path;
}

@Component({
  selector: 'ui-app-shell',
  imports: [RouterLink, UiIcon, UiToastHost],
  templateUrl: './app-shell.html',
  styleUrl: './app-shell.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiAppShell {
  readonly groups = input.required<UiNavGroup[]>();
  /** Назва продукту (жирна частина логотипа). */
  readonly brand = input('HRM');
  /** Назва компанії перед назвою продукту. */
  readonly brandOrg = input('AgriChain');
  /** Символ на плитці логотипа. */
  readonly brandMark = input('Hr');
  readonly navLabel = input('Головне меню');
  readonly skipLabel = input('Перейти до вмісту');

  /** Меню згорнуто до іконок. */
  readonly collapsed = input(false);
  readonly collapseLabel = input('Згорнути меню');
  readonly expandLabel = input('Розгорнути меню');
  /** Ключі згорнутих груп. */
  readonly closedGroups = input<ReadonlySet<string>>(new Set());
  /** Ключі пунктів в обраному (вони показані окремою групою вгорі). */
  readonly pinned = input<ReadonlySet<string>>(new Set());
  readonly pinnedLabel = input('Обране');
  readonly pinLabel = input('Додати в обране');
  readonly unpinLabel = input('Прибрати з обраного');
  /** Триває перехід між сторінками: тонка смужка вгорі панелі. */
  readonly busy = input(false);

  readonly toggleCollapsed = output<void>();
  readonly toggleGroup = output<string>();
  readonly togglePin = output<string>();

  /** Прокручуваний вміст сторінки: оболонка застосунку пам'ятає його прокрутку. */
  readonly main = viewChild.required<ElementRef<HTMLElement>>('main');

  /** Обране — першою групою, у порядку меню. */
  /** Сторінки без свого пункту: початок адреси → адреса пункту, який підсвітити. */
  readonly aliases = input<Readonly<Record<string, string>>>({});

  protected readonly view = computed<UiNavGroup[]>(() => {
    const pins = this.pinned();
    const items = this.groups().flatMap((g) => g.items).filter((i) => i.key && pins.has(i.key));
    return items.length ? [{ key: '__pinned', label: this.pinnedLabel(), items }, ...this.groups()] : this.groups();
  });

  private readonly router = inject(Router);
  private readonly path = toSignal(
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), map((e) => pathOf(e.urlAfterRedirects))), { initialValue: pathOf(this.router.url) });

  /**
   * Адреса пункту, до якого належить сторінка: найдовший збіг за сегментами. `/onboarding/tasks` — свій пункт, а не «Адаптація»;
   * `/development/events` без власного пункту — «Розвиток». Фільтри в адресі не важать.
   */
  protected readonly current = computed(() => {
    const path = aliased(this.path(), this.aliases());
    return this.groups().flatMap((g) => g.items.map((i) => i.link))
      .filter((l) => (l === '/' ? path === '/' : path === l || path.startsWith(`${l}/`)))
      .reduce<string | null>((best, l) => (best && best.length >= l.length ? best : l), null);
  });

  protected isClosed(g: UiNavGroup): boolean { return !this.collapsed() && !!g.key && this.closedGroups().has(g.key); }
}
