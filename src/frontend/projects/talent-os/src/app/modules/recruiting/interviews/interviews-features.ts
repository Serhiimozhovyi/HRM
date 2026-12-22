import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { RecruitingService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { PERMISSIONS } from '../../../core/permissions';

/** Чи ввімкнено співбесіди тоглом `recruiting.interviews`: вимкнений модуль відповідає 404 на тихий пробний запит. Невідомо = показуємо. */
@Injectable({ providedIn: 'root' })
export class InterviewsFeatures {
  private readonly api = inject(RecruitingService);
  private readonly auth = inject(AuthService);
  private readonly state = signal<boolean | null>(null);
  readonly moduleOn = computed(() => this.state() !== false);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  private async probe(): Promise<void> {
    if (!this.auth.hasPermission(PERMISSIONS.candidateRead)) return;
    try {
      await firstValueFrom(this.api.listInterviews({ from: '2000-01-01', to: '2000-01-01' }, new HttpContext().set(SILENT_ERRORS, true)));
      this.state.set(true);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.state.set(false);
    }
  }
}
