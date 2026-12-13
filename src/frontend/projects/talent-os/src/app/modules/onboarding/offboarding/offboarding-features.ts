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
  readonly loaded = signal(false);

  readonly moduleOn = computed(() => this.processOn() !== false);

  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  refresh(): Promise<void> {
    forgetNoExit();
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
    if (this.auth.hasPermission(PERMISSIONS.offboardingMyExit) && this.processOn() !== false && !recentlyNoExit()) {
      try {
        await firstValueFrom(this.api.getMyExit({}, this.quiet()));
        this.hasMyExit.set(true);
        this.processOn.set(true);
        forgetNoExit();
      } catch (e) {
        this.hasMyExit.set(false);
        // 404 = справи немає (або процес вимкнено): тихо, і не повторюємо пробу на кожному завантаженні сторінки.
        if (status(e) === 404) rememberNoExit();
      }
    }
    this.loaded.set(true);
  }
}

/**
 * Відповідь «справи звільнення немає» (404 на `/offboarding/my`) пам'ятаємо у вкладці на {@link NO_EXIT_TTL_MS}: працівник без звільнення
 * не отримує 404 у консолі на кожному завантаженні сторінки (`/care` тощо). Лише прапорець і час, без даних користувача.
 */
const NO_EXIT_KEY = 'hrm.offboarding.no-my-exit';
const NO_EXIT_TTL_MS = 10 * 60 * 1000;

function recentlyNoExit(): boolean {
  try {
    const at = Number(sessionStorage.getItem(NO_EXIT_KEY));
    return at > 0 && Date.now() - at < NO_EXIT_TTL_MS;
  } catch { return false; }
}

function rememberNoExit(): void {
  try { sessionStorage.setItem(NO_EXIT_KEY, String(Date.now())); } catch { /* сховище недоступне — просто запитаємо знову */ }
}

export function forgetNoExit(): void {
  try { sessionStorage.removeItem(NO_EXIT_KEY); } catch { /* немає сховища */ }
}
