import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { filter, map, startWith } from 'rxjs';
import { UiPageHeader, UiTabs } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { ADMIN_TABS } from './admin-tabs';

/** «Керування навчанням»: спільний заголовок і вкладки п'яти сторінок адміністратора навчання. Кожна вкладка має власну адресу. */
@Component({
  selector: 'app-admin-hub',
  imports: [RouterOutlet, RouterLink, TranslocoPipe, UiPageHeader, UiTabs],
  template: `
    <ui-page-header [title]="'devAdmin.title' | transloco" [subtitle]="'devAdmin.sub.' + active() | transloco">
      <a routerLink="/development">{{ 'devAdmin.back' | transloco }}</a>
    </ui-page-header>
    <ui-tabs class="tabs" idPrefix="da" [tabs]="tabs()" [selected]="active()" [label]="'devAdmin.title' | transloco" (selectedChange)="go($event)" />
    <div role="tabpanel" [id]="'da-panel-' + active()" [attr.aria-labelledby]="'da-tab-' + active()"><router-outlet /></div>
  `,
  styles: `.tabs { display: block; margin-bottom: 16px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AdminHub {
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly url = toSignal(this.router.events.pipe(filter((e) => e instanceof NavigationEnd), map(() => this.router.url), startWith(this.router.url)), { initialValue: this.router.url });

  protected readonly active = computed(() => {
    const key = this.url().split('?')[0].split('/')[2];
    return ADMIN_TABS.find((t) => t.key === key)?.key ?? 'courses';
  });
  protected readonly tabs = computed(() => ADMIN_TABS.filter((t) => this.auth.hasPermission(t.permission)).map((t) => ({ key: t.key, label: this.i18n.translate(`devAdmin.tab.${t.key}`) })));

  protected go(key: string): void { void this.router.navigate(['/development', key]); }
}
