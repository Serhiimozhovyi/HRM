import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { HrEventsService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from './hr-events-common';

/**
 * Чи ввімкнено модуль тоглом `hr-events`. Бекенд не віддає тоглів у `/bff/user`: вимкнений модуль відповідає 404,
 * тому достатньо тихого пробного запиту. Невідомо = показуємо; бекенд лишається авторитетом.
 */
@Injectable({ providedIn: 'root' })
export class HrEventsFeatures {
  private readonly api = inject(HrEventsService);
  private readonly auth = inject(AuthService);
  private readonly state = signal<boolean | null>(null);
  readonly moduleOn = computed(() => this.state() !== false);
  /** «Зміна доступів» (тогл `hr-events.access-changes`); невідомо = показуємо. */
  private readonly access = signal<boolean | null>(null);
  readonly accessOn = computed(() => this.access() !== false);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  /** Модуль відповів 404 з іншого екрана. */
  markOff(): void { this.state.set(false); }

  private async probe(): Promise<void> {
    await Promise.all([this.probeModule(), this.probeAccess()]);
  }

  private async probeAccess(): Promise<void> {
    if (!this.auth.hasPermission(PERMISSIONS.accessAssignmentWrite)) return;
    try {
      await firstValueFrom(this.api.listAccessChanges({ status: 'open' }, quiet()));
      this.access.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.access.set(false);
    }
  }

  private async probeModule(): Promise<void> {
    if (!this.auth.hasPermission(PERMISSIONS.hrEventRead)) return;
    try {
      await firstValueFrom(this.api.getHrEventsSummary({}, quiet()));
      this.state.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.state.set(false);
    }
  }
}
