import { DOCUMENT } from '@angular/common';
import { Injectable, InjectionToken, inject, signal } from '@angular/core';
import { HttpTransportType, HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { Subject } from 'rxjs';

export const HUB_URL = '/hubs/app';
const RETRY_MS = [2_000, 5_000, 10_000, 30_000];

/** `aiTaskUpdated`: лише id і стан; дані клієнт бере через REST (з перевіркою прав). */
export interface AiTaskEvent { taskId: string; type: string; status: string; subjectType: string; subjectId: string; }

/** Фабрика з'єднання з хабом (підміняється в тестах). `xsrf` — значення X-XSRF-TOKEN для negotiate. */
export type HubFactory = (url: string, xsrf: string | null) => HubConnection;

export const HUB_FACTORY = new InjectionToken<HubFactory>('HUB_FACTORY', {
  providedIn: 'root',
  factory: () => (url, xsrf) => new HubConnectionBuilder()
    .withUrl(url, {
      // cookie-сесія BFF; antiforgery-токен на negotiate (WebSocket-запит браузер заголовків не приймає — йде cookie)
      withCredentials: true,
      headers: xsrf ? { 'X-XSRF-TOKEN': xsrf } : {},
      transport: HttpTransportType.WebSockets | HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling,
    })
    .withAutomaticReconnect([0, 2_000, 5_000, 10_000, 30_000])
    .configureLogging(LogLevel.Warning)
    .build(),
});

function readCookie(cookies: string, name: string): string | null {
  for (const part of cookies.split(';')) {
    const [k, ...v] = part.trim().split('=');
    if (k === name) return decodeURIComponent(v.join('='));
  }
  return null;
}

/**
 * Одне SignalR-з'єднання з `/hubs/app` після входу. Джерело правди — REST: повідомлення несуть лише id і стан,
 * після перепідключення сховища перечитують дані (`reconnected$`). Поки хаб недоступний, `connected()` = false,
 * і споживачі лишаються на опитуванні.
 */
@Injectable({ providedIn: 'root' })
export class RealtimeService {
  private readonly factory = inject(HUB_FACTORY);
  private readonly document = inject(DOCUMENT);

  private readonly _connected = signal(false);
  readonly connected = this._connected.asReadonly();
  readonly aiTaskUpdated$ = new Subject<AiTaskEvent>();
  readonly inboxChanged$ = new Subject<void>();
  readonly reconnected$ = new Subject<void>();

  private started = false;
  private stopped = false;
  private connection: HubConnection | null = null;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;

  /** Ідемпотентно: викликається з оболонки після входу. */
  start(): void {
    if (this.started) return;
    this.started = true;
    this.stopped = false;
    void this.connect(0);
  }

  stop(): void {
    this.stopped = true;
    this.started = false;
    if (this.retryTimer) clearTimeout(this.retryTimer);
    this._connected.set(false);
    void this.connection?.stop();
    this.connection = null;
  }

  private async connect(attempt: number): Promise<void> {
    if (this.stopped) return;
    // нове з'єднання на кожну спробу: cookie XSRF-TOKEN міг змінитися
    const connection = this.factory(HUB_URL, readCookie(this.document.cookie, 'XSRF-TOKEN'));
    this.connection = connection;
    connection.on('aiTaskUpdated', (e: AiTaskEvent) => this.aiTaskUpdated$.next(e));
    connection.on('inboxChanged', () => this.inboxChanged$.next());
    connection.onreconnecting(() => this._connected.set(false));
    connection.onreconnected(() => { this._connected.set(true); this.reconnected$.next(); });
    connection.onclose(() => {
      this._connected.set(false);
      if (!this.stopped) this.schedule(1);
    });
    try {
      await connection.start();
      this._connected.set(true);
      if (attempt > 0) this.reconnected$.next();
    } catch {
      this._connected.set(false);
      this.schedule(attempt + 1);
    }
  }

  private schedule(attempt: number): void {
    if (this.stopped) return;
    const delay = RETRY_MS[Math.min(Math.max(attempt - 1, 0), RETRY_MS.length - 1)];
    this.retryTimer = setTimeout(() => void this.connect(attempt), delay);
  }
}
