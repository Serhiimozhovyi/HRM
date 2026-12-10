import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { HrControlService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { CONTROL_PERMISSIONS, quiet } from './control-common';

/**
 * Чи ввімкнено «Строки і контроль даних» тоглами `hr-deadlines` / `hr-data-check`. Бекенд не віддає тоглів у `/bff/user`: вимкнена функція
 * відповідає 404, тож достатньо тихого пробного запиту. Невідомо = показуємо; бекенд лишається авторитетом.
 * Військовий облік не пробуємо: кожен його запит пишеться в журнал доступу, тож меню рахується лише за дозволом.
 */
@Injectable({ providedIn: 'root' })
export class ControlFeatures {
  private readonly api = inject(HrControlService);
  private readonly auth = inject(AuthService);
  private readonly state = signal<boolean | null>(null);
  readonly moduleOn = computed(() => this.state() !== false);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  markOff(): void { this.state.set(false); }

  private async probe(): Promise<void> {
    if (!CONTROL_PERMISSIONS.some((p) => this.auth.hasPermission(p))) return;
    try {
      await firstValueFrom(this.api.getHrControlSummary({}, quiet()));
      this.state.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.state.set(false);
    }
  }
}
