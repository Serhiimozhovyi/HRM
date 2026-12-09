import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NotificationDto, NotificationsService as NotificationsApi } from 'api';
import { EMPTY, catchError, switchMap, tap, timer } from 'rxjs';

export const NOTIFICATIONS_POLL_MS = 60_000;

/** Повідомлення в застосунку: опитування GET notifications раз на 60 с (SignalR — пізніше, див. TDD). */
@Injectable({ providedIn: 'root' })
export class NotificationsStore {
  private readonly api = inject(NotificationsApi);
  private readonly destroyRef = inject(DestroyRef);

  private readonly _items = signal<NotificationDto[]>([]);
  readonly items = this._items.asReadonly();
  readonly unreadCount = computed(() => this._items().filter((n) => !n.read).length);
  private started = false;

  start(): void {
    if (this.started) return;
    this.started = true;
    timer(0, NOTIFICATIONS_POLL_MS)
      .pipe(
        // помилка одного опитування (toast уже показав interceptor) не зупиняє наступні
        switchMap(() => this.api.listNotifications().pipe(catchError(() => EMPTY))),
        tap((res) => this._items.set(res.items)),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe();
  }

  markRead(id: string): void {
    this.api.markNotificationRead({ id }).subscribe(() =>
      this._items.update((list) => list.map((n) => (n.id === id ? { ...n, read: true } : n))),
    );
  }
}
