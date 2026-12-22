import { ChangeDetectionStrategy, Component, HostListener, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiIcon } from 'ui';
import { NotificationsStore } from '../core/notifications/notifications.store';
import { KyivDatePipe } from '../core/format/format.pipes';

@Component({
  selector: 'app-notification-bell',
  imports: [UiIcon, TranslocoPipe, KyivDatePipe],
  template: `
    <button type="button" class="bell" [attr.aria-label]="'notifications.open' | transloco"
            [attr.aria-expanded]="open()" aria-haspopup="true" (click)="open.set(!open())">
      <ui-icon name="bell" />
      @if (service.unreadCount() > 0) {
        <span class="cnt" [attr.aria-label]="'notifications.unread' | transloco: { count: service.unreadCount() }">
          {{ service.unreadCount() }}
        </span>
      }
    </button>
    @if (open()) {
      <div class="pop" role="dialog" [attr.aria-label]="'notifications.title' | transloco">
        <h2>{{ 'notifications.title' | transloco }}</h2>
        @for (n of service.items(); track n.id) {
          <div class="n" [class.unread]="!n.read">
            <button type="button" class="n-main" (click)="openItem(n.id, n.link)">
              <strong>{{ n.title }}</strong>
              @if (n.body) { <span>{{ n.body }}</span> }
              <time class="ui-mono">{{ n.createdAt | kyivDate: true }}</time>
            </button>
            @if (!n.read) {
              <button type="button" class="mark" [attr.aria-label]="'notifications.markRead' | transloco"
                      (click)="service.markRead(n.id)"><ui-icon name="check" [size]="14" /></button>
            }
          </div>
        } @empty {
          <p class="empty">{{ 'notifications.empty' | transloco }}</p>
        }
      </div>
    }
  `,
  styles: `
    :host { position: relative; display: inline-flex; }
    .bell { position: relative; width: 32px; height: 32px; border: 0; border-radius: 7px; background: transparent; color: var(--ui-ink-2); display: grid; place-items: center; cursor: pointer; }
    .bell:hover { background: var(--ui-hover); }
    .cnt { position: absolute; top: -3px; left: 17px; min-width: 16px; height: 16px; border-radius: 8px; padding: 0 4px; background: var(--ui-acc-solid); color: var(--ui-on-acc); font: 600 10px/16px var(--ui-mono); text-align: center; }
    .pop { position: absolute; right: 0; top: 38px; width: 360px; max-height: 420px; overflow: auto; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); box-shadow: var(--ui-shadow-pop); z-index: 100; padding: 8px; }
    h2 { font-size: 13px; padding: 4px 8px 8px; }
    .n { display: flex; align-items: flex-start; gap: 4px; border-radius: 8px; }
    .n.unread { background: var(--ui-acc-2); }
    .n-main { flex: 1; text-align: left; border: 0; background: transparent; padding: 8px; display: flex; flex-direction: column; gap: 2px; font: 400 13px var(--ui-sans); color: var(--ui-ink); cursor: pointer; }
    .n-main span { color: var(--ui-ink-2); }
    time { font-size: 11px; color: var(--ui-mute); }
    .mark { border: 0; background: transparent; color: var(--ui-acc); padding: 8px; cursor: pointer; }
    .empty { padding: 12px 8px; color: var(--ui-mute); font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NotificationBell {
  protected readonly service = inject(NotificationsStore);
  private readonly router = inject(Router);
  protected readonly open = signal(false);

  constructor() {
    this.service.start();
  }

  @HostListener('document:keydown.escape')
  protected close(): void {
    this.open.set(false);
  }

  protected openItem(id: string, link?: string | null): void {
    this.service.markRead(id);
    this.open.set(false);
    if (link?.startsWith('/')) void this.router.navigateByUrl(link);
  }
}
