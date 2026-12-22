import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CompensationService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';

/** Чи показувати «Контроль ФОП»: тогл `comp.payroll` вимкнено — 404, область лише підрозділу — 403. Невідомо = показуємо; авторитет — бекенд. */
@Injectable({ providedIn: 'root' })
export class PayrollFeatures {
  private readonly api = inject(CompensationService);
  private readonly auth = inject(AuthService);
  private readonly state = signal<boolean | null>(null);
  readonly on = computed(() => this.state() !== false);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  private async probe(): Promise<void> {
    if (!this.auth.hasPermission(PERMISSIONS.payrollRead)) return;
    try {
      await firstValueFrom(this.api.listPayrollMonths({}, quiet()));
      this.state.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && (e.status === 404 || e.status === 403)) this.state.set(false);
    }
  }
}
