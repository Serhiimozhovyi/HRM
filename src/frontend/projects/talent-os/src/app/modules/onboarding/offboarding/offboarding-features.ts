import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { ExitReferenceDto, OffboardingService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { PERMISSIONS } from '../../../core/permissions';

/**
 * Які частини звільнення ввімкнені тоглами. Як і в онбордингу, бекенд не віддає тоглів у `/bff/user`: вимкнений процес відповідає 404,
 * тому достатньо тихого пробного запиту (`/reference` для кадровика, HRBP і керівника; `/my` для працівника зі справою).
 * Невідомо = показуємо; бекенд лишається авторитетом.
 */
@Injectable({ providedIn: 'root' })
export class OffboardingFeatures {
  private readonly api = inject(OffboardingService);
  private readonly auth = inject(AuthService);
  private readonly quiet = () => new HttpContext().set(SILENT_ERRORS, true);

  readonly reference = signal<ExitReferenceDto | null>(null);
  private readonly processOn = signal<boolean | null>(null);
  /** У працівника є справа звільнення («Мій вихід» має що показати). */
  readonly hasMyExit = signal(false);
  /** Канал «Конфіденційно до HR» увімкнено. */
  readonly intentOn = signal(false);
  readonly loaded = signal(false);

  readonly moduleOn = computed(() => this.processOn() !== false);

  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  refresh(): Promise<void> {
    this.pending = this.probe();
    return this.pending;
  }

  private async probe(): Promise<void> {
    const status = (e: unknown) => (e instanceof HttpErrorResponse ? e.status : 0);
    if (this.auth.hasPermission(PERMISSIONS.offboardingCaseRead)) {
      try {
        this.reference.set(await firstValueFrom(this.api.getExitReference({}, this.quiet())));
        this.processOn.set(true);
      } catch (e) { if (status(e) === 404) this.processOn.set(false); }
    }
    if (this.auth.hasPermission(PERMISSIONS.offboardingMyExit) && this.processOn() !== false) {
      try {
        await firstValueFrom(this.api.getMyExit({}, this.quiet()));
        this.hasMyExit.set(true);
        this.processOn.set(true);
      } catch { this.hasMyExit.set(false); }
    }
    try {
      await firstValueFrom(this.api.getMyLeaveIntent({}, this.quiet()));
      this.intentOn.set(true);
    } catch { this.intentOn.set(false); }
    this.loaded.set(true);
  }
}
