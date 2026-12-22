import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { OnboardingService, ReferenceDto } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { PERMISSIONS } from '../../core/permissions';

/**
 * Які частини онбордингу ввімкнені тоглами. Бекенд не віддає тоглів у `/bff/user`; вимкнений модуль відповідає 404,
 * тому достатньо тихого пробного запиту (`/reference` для кадровика й керівника, `/my` для новачка, `/tasks` для виконавця).
 * Невідомо (ще не завантажено) = показуємо: бекенд лишається авторитетом, 404 обробляють самі екрани.
 */
@Injectable({ providedIn: 'root' })
export class OnboardingFeatures {
  private readonly api = inject(OnboardingService);
  private readonly auth = inject(AuthService);
  private readonly quiet = () => new HttpContext().set(SILENT_ERRORS, true);

  readonly reference = signal<ReferenceDto | null>(null);
  private readonly module = signal<boolean | null>(null);
  private readonly cabinet = signal<boolean | null>(null);
  readonly hasMentees = signal(false);
  readonly loaded = signal(false);

  readonly moduleOn = computed(() => this.module() !== false);
  readonly probationOn = computed(() => this.moduleOn() && (this.reference()?.probationEnabled ?? true));
  readonly cabinetOn = computed(() => this.moduleOn() && (this.cabinet() ?? this.reference()?.cabinetEnabled ?? true));
  /** Пропозиції керівників до планів адаптації (Q-370). */
  readonly proposalsOn = computed(() => this.moduleOn() && (this.reference()?.templateProposals ?? false));
  readonly welcomeAutoSend = computed(() => this.reference()?.welcomeAutoSend ?? false);

  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  private async probe(): Promise<void> {
    const has = (p: string) => this.auth.hasPermission(p);
    const call = async <T>(request: Promise<T>): Promise<{ ok: true; value: T } | { ok: false; status: number }> => {
      try { return { ok: true, value: await request }; } catch (e) { return { ok: false, status: e instanceof HttpErrorResponse ? e.status : 0 }; }
    };

    if (has(PERMISSIONS.onboardingCaseRead)) {
      const r = await call(firstValueFrom(this.api.getOnboardingReference({}, this.quiet())));
      if (r.ok) { this.reference.set(r.value); this.module.set(true); } else if (r.status === 404) this.module.set(false);
    } else if (has(PERMISSIONS.onboardingTaskExecute)) {
      const r = await call(firstValueFrom(this.api.listOnboardingTasks({ limit: 1 }, this.quiet())));
      if (r.ok) this.module.set(true); else if (r.status === 404) this.module.set(false);
    }
    if (has(PERMISSIONS.onboardingMyPlan) && this.module() !== false) {
      const my = await call(firstValueFrom(this.api.getMyOnboardingPlan({}, this.quiet())));
      if (my.ok) this.cabinet.set(true); else if (my.status === 404) this.cabinet.set(false);
      if (this.cabinet() !== false) {
        const mentees = await call(firstValueFrom(this.api.listMyMentees({}, this.quiet())));
        this.hasMentees.set(mentees.ok && mentees.value.length > 0);
      }
    }
    this.loaded.set(true);
  }

  /** Примусове перечитування (після зміни тоглів чи помилки 404 на екрані). */
  refresh(): Promise<void> {
    this.pending = this.probe();
    return this.pending;
  }
}
