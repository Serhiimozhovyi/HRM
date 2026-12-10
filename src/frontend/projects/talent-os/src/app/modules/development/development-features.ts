import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { DevelopmentService } from 'api';
import { Observable, firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from './development-common';

/**
 * Чи ввімкнено «Розвиток персоналу» (тогл `development`) і запити HR на навчання (`development.hr-requests`). Бекенд не віддає тоглів у `/bff/user`:
 * вимкнена функція відповідає 404, тож достатньо тихого пробного запиту. Невідомо = показуємо; бекенд лишається авторитетом.
 */
@Injectable({ providedIn: 'root' })
export class DevelopmentFeatures {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly module = signal<boolean | null>(null);
  private readonly requests = signal<boolean | null>(null);
  readonly moduleOn = computed(() => this.module() !== false);
  readonly requestsOn = computed(() => this.module() !== false && this.requests() !== false);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  markOff(): void { this.module.set(false); }

  private async probe(): Promise<void> {
    const has = (p: string) => this.auth.hasPermission(p);
    const call: (() => Observable<unknown>) | null = has(PERMISSIONS.learningSelf) ? () => this.api.getMyLearning({}, quiet())
      : has(PERMISSIONS.learningTeamRead) ? () => this.api.getLearningTeamSummary({}, quiet())
      : has(PERMISSIONS.learningCatalogRead) ? () => this.api.listLearningCourses({ limit: 1 }, quiet())
      : null;
    if (!call) return;
    try {
      await firstValueFrom(call());
      this.module.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) { this.module.set(false); return; }
    }
    if (has(PERMISSIONS.learningRequestHandle)) {
      try {
        await firstValueFrom(this.api.listLearningRequests({}, quiet()));
        this.requests.set(true);
      } catch (e) {
        if (e instanceof HttpErrorResponse && e.status === 404) this.requests.set(false);
      }
    }
  }
}
