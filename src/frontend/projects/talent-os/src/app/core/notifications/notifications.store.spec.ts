import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { NotificationsService } from 'api';
import { Subject, of } from 'rxjs';
import { RealtimeService } from '../realtime/realtime.service';
import { NOTIFICATIONS_POLL_MS, NOTIFICATIONS_PUSH_POLL_MS, NotificationsStore } from './notifications.store';

describe('NotificationsStore', () => {
  const list = vi.fn();
  const connected = signal(false);
  const inbox$ = new Subject<void>();
  const reconnected$ = new Subject<void>();

  beforeEach(() => {
    vi.useFakeTimers();
    list.mockReset().mockReturnValue(of({ items: [{ id: 'n1', title: 'T', body: null, link: null, read: false, createdAt: '2026-12-09T10:00:00Z' }] }));
    connected.set(false);
    TestBed.configureTestingModule({
      providers: [
        { provide: NotificationsService, useValue: { listNotifications: list } },
        { provide: RealtimeService, useValue: { connected, inboxChanged$: inbox$, reconnected$ } },
      ],
    });
  });
  afterEach(() => vi.useRealTimers());

  it('без хаба опитує раз на 60 с', async () => {
    const store = TestBed.inject(NotificationsStore);
    store.start();
    TestBed.tick();
    await vi.advanceTimersByTimeAsync(0);
    expect(list).toHaveBeenCalledTimes(1);
    expect(store.unreadCount()).toBe(1);
    await vi.advanceTimersByTimeAsync(NOTIFICATIONS_POLL_MS);
    expect(list).toHaveBeenCalledTimes(2);
  });

  it('inboxChanged від SignalR одразу перечитує; з хабом запасне опитування рідше (5 хв)', async () => {
    connected.set(true);
    const store = TestBed.inject(NotificationsStore);
    store.start();
    TestBed.tick();
    await vi.advanceTimersByTimeAsync(0);
    list.mockClear();
    inbox$.next();
    expect(list).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(NOTIFICATIONS_POLL_MS * 2);
    expect(list).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(NOTIFICATIONS_PUSH_POLL_MS);
    expect(list).toHaveBeenCalledTimes(2);
  });
});
