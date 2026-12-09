import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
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
}
