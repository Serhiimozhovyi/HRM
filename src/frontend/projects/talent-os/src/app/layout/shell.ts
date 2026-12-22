import { CdkMenu, CdkMenuItem, CdkMenuItemRadio, CdkMenuTrigger } from '@angular/cdk/menu';
import { AfterViewInit, ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationCancel, NavigationEnd, NavigationError, NavigationStart, Router, RouterLink, RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiAppShell, UiIcon } from 'ui';
import { AuthService } from '../core/auth/auth.service';
import { RealtimeService } from '../core/realtime/realtime.service';
import { ManagerInbox } from '../modules/manager/manager-common';
import { PsychFeatures } from '../modules/psych/psych-features';
import { TelegramFeatures } from '../modules/telegram/telegram-features';
import { CommandPalette } from './command-palette';
import { Hotkeys } from './hotkeys';
import { NAV_ALIASES, NavModel } from './nav-model';
import { NotificationBell } from './notification-bell';
import { PageTitle } from './page-title';
import { ThemeChoice, UiPrefs } from './prefs';
import { RecordTabs } from './record-tabs';
import { ScrollMemory } from './scroll-memory';
import { ShortcutsHelp } from './shortcuts-help';
import { Workspace, pathOf } from './workspace';

@Component({
  selector: 'app-shell',
  imports: [UiAppShell, UiIcon, RouterOutlet, RouterLink, NotificationBell, RecordTabs, CommandPalette, ShortcutsHelp, TranslocoPipe, CdkMenu, CdkMenuItem, CdkMenuItemRadio, CdkMenuTrigger],
  template: `
    <ui-app-shell [groups]="nav.groups()" [aliases]="aliases" [brand]="'app.name' | transloco" [navLabel]="'nav.label' | transloco" [skipLabel]="'nav.skip' | transloco"
                  [collapsed]="prefs.collapsed()" [closedGroups]="prefs.closedGroups()" [pinned]="prefs.pinned()" [busy]="busy()"
                  [collapseLabel]="'nav.collapse' | transloco" [expandLabel]="'nav.expand' | transloco" [pinnedLabel]="'nav.pinned' | transloco"
                  [pinLabel]="'nav.pin' | transloco" [unpinLabel]="'nav.unpin' | transloco"
                  (toggleCollapsed)="prefs.toggleCollapsed()" (toggleGroup)="prefs.toggleGroup($event)" (togglePin)="prefs.togglePin($event)">
      <button uiShellNavTop type="button" class="search" [class.rail]="prefs.collapsed()" (click)="keys.openPalette()" [attr.aria-label]="'palette.open' | transloco" [attr.title]="('palette.open' | transloco) + ' (Ctrl+K)'" data-test="open-palette">
        <ui-icon name="search" />
        @if (!prefs.collapsed()) { <span>{{ 'palette.open' | transloco }}</span><kbd class="ui-kbd">Ctrl K</kbd> }
      </button>

      <div uiShellTopbar class="topbar">
        <app-record-tabs />
        @if (nav.create().length) {
          <button type="button" class="create" [cdkMenuTriggerFor]="createMenu" data-test="create-menu"><ui-icon name="plus" />{{ 'nav.create.button' | transloco }}</button>
        }
        <app-notification-bell />
        <button type="button" class="user" [cdkMenuTriggerFor]="userMenu" [attr.aria-label]="'nav.user.menu' | transloco" [attr.title]="auth.user()?.name" data-test="user-menu">{{ initials() }}</button>
      </div>
      <router-outlet />
    </ui-app-shell>

    <ng-template #createMenu>
      <div class="ui-menu" cdkMenu>
        @for (a of nav.create(); track a.key) {
          <a class="ui-menu-item" cdkMenuItem [routerLink]="a.link" (cdkMenuItemTriggered)="go(a.link)"><ui-icon [name]="a.icon" />{{ a.label }}</a>
        }
      </div>
    </ng-template>
    <ng-template #userMenu>
      <div class="ui-menu" cdkMenu>
        <div class="ui-menu-label"><strong class="who">{{ auth.user()?.name }}</strong></div>
        <div class="ui-menu-sep" role="separator"></div>
        <div class="ui-menu-label" id="theme-label">{{ 'nav.user.theme' | transloco }}</div>
        @for (t of themes; track t.value) {
          <button type="button" class="ui-menu-item" cdkMenuItemRadio [cdkMenuItemChecked]="prefs.theme() === t.value" (cdkMenuItemTriggered)="prefs.setTheme(t.value)" [attr.data-test]="'theme-' + t.value">
            <ui-icon [name]="t.icon" />{{ 'nav.user.' + t.value | transloco }}@if (prefs.theme() === t.value) { <span class="end"><ui-icon name="check" /></span> }
          </button>
        }
        <div class="ui-menu-sep" role="separator"></div>
        @if (telegram.mine()) {
          <a class="ui-menu-item" cdkMenuItem routerLink="/me/telegram" (cdkMenuItemTriggered)="go('/me/telegram')" data-test="my-telegram"><ui-icon name="bell" />{{ 'nav.user.telegram' | transloco }}</a>
        }
        <button type="button" class="ui-menu-item" cdkMenuItem (cdkMenuItemTriggered)="keys.help.set(true)"><ui-icon name="keyboard" />{{ 'nav.user.shortcuts' | transloco }}<span class="end"><kbd class="ui-kbd">?</kbd></span></button>
        <a class="ui-menu-item" cdkMenuItem href="/bff/logout" (click)="logout()" data-test="logout"><ui-icon name="log-out" />{{ 'auth.logout' | transloco }}</a>
      </div>
    </ng-template>

    @if (keys.palette()) { @defer (on immediate) { <app-command-palette [createOnly]="keys.createOnly()" (closed)="keys.palette.set(false)" /> } }
    @if (keys.help()) { @defer (on immediate) { <app-shortcuts-help (closed)="keys.help.set(false)" /> } }
  `,
  styles: `
    .topbar { display: contents; }
    .search { display: flex; align-items: center; gap: 9px; height: 32px; margin: 0 10px 8px; padding: 0 6px 0 8px; border: 1px solid var(--ui-line-2); border-radius: 7px; background: var(--ui-bg); color: var(--ui-mute); font: 400 13px var(--ui-sans); cursor: pointer; }
    .search:hover { border-color: var(--ui-mute-2); color: var(--ui-ink); }
    .search .ui-kbd { margin-left: auto; border: 0; background: var(--ui-bg-3); }
    .search.rail { justify-content: center; padding: 0; }
    .create { flex: none; display: flex; align-items: center; gap: 6px; height: 30px; padding: 0 10px 0 8px; border: 1px solid var(--ui-line-2); border-radius: 7px; background: var(--ui-bg); color: var(--ui-ink); font: 500 13px var(--ui-sans); cursor: pointer; }
    .create:hover { background: var(--ui-bg-2); border-color: var(--ui-mute-2); }
    .user { flex: none; width: 30px; height: 30px; margin-left: 4px; border: 0; border-radius: 50%; background: var(--ui-acc-2); color: var(--ui-acc); font: 600 12px var(--ui-sans); cursor: pointer; }
    .user:hover { background: var(--ui-acc-3); }
    .who { color: var(--ui-ink); font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell implements AfterViewInit {
  protected readonly auth = inject(AuthService);
  protected readonly nav = inject(NavModel);
  protected readonly aliases = NAV_ALIASES;
  protected readonly prefs = inject(UiPrefs);
  protected readonly keys = inject(Hotkeys);
  protected readonly telegram = inject(TelegramFeatures);
  private readonly psych = inject(PsychFeatures);
  private readonly workspace = inject(Workspace);
  private readonly inbox = inject(ManagerInbox);
  private readonly pageTitle = inject(PageTitle);
  private readonly router = inject(Router);
  private readonly destroy = inject(DestroyRef);
  private readonly scroll = inject(ScrollMemory);
  private readonly ui = viewChild.required(UiAppShell);

  protected readonly busy = signal(false);
  protected readonly themes: { value: ThemeChoice; icon: 'sun' | 'moon' | 'monitor' }[] = [
    { value: 'light', icon: 'sun' }, { value: 'dark', icon: 'moon' }, { value: 'system', icon: 'monitor' },
  ];
  protected readonly initials = computed(() => (this.auth.user()?.name ?? '').split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]).join('').toUpperCase() || '?');

  constructor() {
    // SignalR після входу (cookie-сесія) і стан функцій для меню
    inject(RealtimeService).start();
    this.nav.load();
    this.keys.start(this.destroy);
    this.workspace.visited(this.router.url);
    void this.inbox.refresh();
    this.router.events.pipe(takeUntilDestroyed()).subscribe((e) => {
      if (e instanceof NavigationStart) this.busy.set(pathOf(e.url) !== pathOf(this.router.url));
      else if (e instanceof NavigationEnd || e instanceof NavigationCancel || e instanceof NavigationError) this.busy.set(false);
      if (e instanceof NavigationEnd) {
        this.workspace.visited(e.urlAfterRedirects);
        // Лічильник «Вхідні» оновлюється при зміні маршруту, без опитування.
        void this.inbox.refresh();
      }
    });
  }

  ngAfterViewInit(): void {
    const main = this.ui().main().nativeElement;
    this.pageTitle.watch(main, this.destroy);
    this.scroll.attach(main, this.destroy);
  }

  protected go(link: string): void { void this.router.navigateByUrl(link); }

  /** Вихід: стан психслужби й назви відкритих карток не лишаються в браузері. */
  protected logout(): void {
    this.psych.clear();
    this.workspace.clear();
  }
}
