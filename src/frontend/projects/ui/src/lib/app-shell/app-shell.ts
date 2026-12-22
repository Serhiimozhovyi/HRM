import { ChangeDetectionStrategy, Component, ElementRef, computed, input, output, viewChild } from '@angular/core';
import { IsActiveMatchOptions, RouterLink, RouterLinkActive } from '@angular/router';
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

/** Оболонка: бічне меню з групами модулів (згортається до смужки іконок) і «вставна» панель вмісту. */
@Component({
  selector: 'ui-app-shell',
  imports: [RouterLink, RouterLinkActive, UiIcon, UiToastHost],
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

  /** Точний збіг шляху без параметрів адреси: фільтри сторінки не знімають підсвічування пункту. */
  protected readonly exactPath: IsActiveMatchOptions = { paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' };
  protected readonly prefixPath: IsActiveMatchOptions = { paths: 'subset', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' };

  /** Обране — першою групою, у порядку меню. */
  protected readonly view = computed<UiNavGroup[]>(() => {
    const pins = this.pinned();
    const items = this.groups().flatMap((g) => g.items).filter((i) => i.key && pins.has(i.key));
    return items.length ? [{ key: '__pinned', label: this.pinnedLabel(), items }, ...this.groups()] : this.groups();
  });

  /**
   * Пункт активний лише за точним збігом, якщо це «/» або в меню є вкладений маршрут
   * (`/onboarding` і `/onboarding/tasks`): інакше підсвічуються обидва.
   */
  protected readonly exactLinks = computed(() => {
    const links = this.groups().flatMap((g) => g.items.map((i) => i.link));
    return new Set(links.filter((l) => l === '/' || links.some((o) => o.startsWith(`${l}/`))));
  });

  protected isClosed(g: UiNavGroup): boolean { return !this.collapsed() && !!g.key && this.closedGroups().has(g.key); }
}
