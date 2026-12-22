import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { IsActiveMatchOptions, RouterLink, RouterLinkActive } from '@angular/router';
import { UiIcon } from '../icon/icon';
import type { UiIconName } from '../icon/icons';
import { UiToastHost } from '../toast/toast';

export interface UiNavItem {
  label: string;
  icon: UiIconName;
  /** Маршрут; без нього або з `disabled` пункт показується неактивним. */
  link?: string;
  disabled?: boolean;
  /** Підказка для неактивного пункту. */
  disabledHint?: string;
  /** Лічильник праворуч (наприклад, кількість вхідних); 0 і порожнє не показуються. */
  badge?: number | null;
}

export interface UiNavGroup {
  label: string;
  items: UiNavItem[];
}

/** Оболонка: бічне меню з групами модулів і «вставна» панель вмісту. */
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

  /** Точний збіг шляху без параметрів адреси: фільтри сторінки не знімають підсвічування пункту. */
  protected readonly exactPath: IsActiveMatchOptions = { paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' };

  /**
   * Пункт активний лише за точним збігом, якщо це «/» або в меню є вкладений маршрут
   * (`/onboarding` і `/onboarding/tasks`): інакше підсвічуються обидва.
   */
  protected readonly exactLinks = computed(() => {
    const links = this.groups().flatMap((g) => g.items.map((i) => i.link).filter((l): l is string => !!l));
    return new Set(links.filter((l) => l === '/' || links.some((o) => o.startsWith(`${l}/`))));
  });
}
