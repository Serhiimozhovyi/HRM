import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { NotificationsService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';

/**
 * Канал Telegram (ADR-0040): `on` — бота підключено й функцію ввімкнено; `connected` — мій чат підключено (тоді сторінка потрібна й з вимкненим
 * каналом, щоб відключитися); `test` — працює заглушка, є сторінка «Тестовий Telegram».
 */
@Injectable({ providedIn: 'root' })
export class TelegramFeatures {
  private readonly api = inject(NotificationsService);
  private readonly auth = inject(AuthService);
  private readonly state = signal({ on: false, connected: false, test: false });
  readonly on = computed(() => this.state().on);
  readonly mine = computed(() => this.state().on || this.state().connected);
  readonly test = computed(() => this.state().test);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  connected(value: boolean): void { this.state.update((s) => ({ ...s, connected: value })); }

  private async probe(): Promise<void> {
    try {
      const me = await firstValueFrom(this.api.getMyTelegram({}, quiet()));
      this.state.set({ on: me.enabled, connected: me.connected, test: false });
      if (!me.enabled || !this.auth.hasPermission(PERMISSIONS.telegramTest)) return;
      await firstValueFrom(this.api.listTelegramTestMessages({}, quiet()));
      this.state.update((s) => ({ ...s, test: true }));
    } catch (e) {
      // 404 тестової сторінки — справжній бот; інший збій — пунктів просто немає.
      if (!(e instanceof HttpErrorResponse)) throw e;
    }
  }
}
