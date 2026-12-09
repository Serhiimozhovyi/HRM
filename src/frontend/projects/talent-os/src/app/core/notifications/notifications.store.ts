import { DestroyRef, Injectable, Injector, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { NotificationDto, NotificationsService as NotificationsApi } from 'api';
import { EMPTY, Subject, catchError, merge, switchMap, tap, timer } from 'rxjs';
import { RealtimeService } from '../realtime/realtime.service';

/** Запасне опитування, коли хаб SignalR недоступний. */
export const NOTIFICATIONS_POLL_MS = 60_000;
/** Коли хаб підключено, повідомлення приходять «пушем»; опитування лишається запасним шляхом раз на 5 хв. */
export const NOTIFICATIONS_PUSH_POLL_MS = 300_000;

/** Повідомлення в застосунку: `inboxChanged` (SignalR) → перечитати; без хабу — опитування раз на 60 с. */
@Injectable({ providedIn: 'root' })
export class NotificationsStore {
  private readonly api = inject(NotificationsApi);
  private readonly realtime = inject(RealtimeService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);

  private readonly _items = signal<NotificationDto[]>([]);
  readonly items = this._items.asReadonly();
  readonly unreadCount = computed(() => this._items().filter((n) => !n.read).length);
  private started = false;

  start(): void {
    if (this.started) return;
    this.started = true;
    const push = merge(this.realtime.inboxChanged$, this.realtime.reconnected$);
    // інтервал перезапускається при зміні стану хаба: 60 с без нього, 5 хв з ним
    const poll = toObservable(this.realtime.connected, { injector: this.injector }).pipe(
      switchMap((connected) => timer(0, connected ? NOTIFICATIONS_PUSH_POLL_MS : NOTIFICATIONS_POLL_MS)),
    );
    const trigger = new Subject<void>();
    merge(poll, push).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => trigger.next());
    trigger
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
