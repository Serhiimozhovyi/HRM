import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { HrRequestsService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from './hr-requests-common';

/**
 * Чи ввімкнено модуль запитів тоглом `hr-requests`. Бекенд не віддає тоглів у `/bff/user`: вимкнений модуль відповідає 404,
 * тому достатньо тихого пробного запиту. Невідомо = показуємо; бекенд лишається авторитетом.
 */
@Injectable({ providedIn: 'root' })
export class HrRequestsFeatures {
  private readonly api = inject(HrRequestsService);
  private readonly auth = inject(AuthService);
  private readonly state = signal<boolean | null>(null);
  readonly moduleOn = computed(() => this.state() !== false);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  /** Модуль відповів 404 з іншого екрана. */
  markOff(): void { this.state.set(false); }

  private async probe(): Promise<void> {
    if (!this.auth.hasPermission(PERMISSIONS.hrRequestRead)) return;
    try {
      await firstValueFrom(this.api.listHrRequests({ view: 'mine', limit: 1 }, quiet()));
      this.state.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.state.set(false);
    }
  }
}
