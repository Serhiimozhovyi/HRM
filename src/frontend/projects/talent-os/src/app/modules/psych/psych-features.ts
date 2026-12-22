import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { PsychologyService } from 'api';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from './psych-common';

/**
 * Які частини психологічної підтримки ввімкнені тоглами. Бекенд не віддає тоглів у `/bff/user`; вимкнена функція
 * відповідає 404, тому достатньо тихого пробного запиту. Відповіді проби не зберігаються (лише прапори);
 * невідомо (ще не завантажено) = показуємо, бекенд лишається авторитетом.
 */
@Injectable({ providedIn: 'root' })
export class PsychFeatures {
  private readonly api = inject(PsychologyService);
  private readonly auth = inject(AuthService);

  private readonly selfBooking = signal<boolean | null>(null);
  private readonly workspace = signal<boolean | null>(null);
  private readonly stats = signal<boolean | null>(null);
  private readonly groups = signal<boolean | null>(null);
  private readonly materials = signal<boolean | null>(null);
  readonly unavailable = signal(false);
  readonly loaded = signal(false);

  readonly selfBookingOn = computed(() => this.selfBooking() !== false);
  readonly workspaceOn = computed(() => this.workspace() !== false);
  readonly statsOn = computed(() => this.stats() !== false);
  /** Самозапис на заходи (`psych.groups.self-registration`): кнопку «Заходи» показуємо лише після підтвердженої проби. */
  readonly groupsOn = computed(() => this.groups() === true);

  /** Бібліотека матеріалів (`psych.materials`): лише після підтвердженої проби, від самозапису не залежить. */
  readonly materialsOn = computed(() => this.materials() === true);

  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  refresh(): Promise<void> {
    this.pending = this.probe();
    return this.pending;
  }

  /** Скидає стан (вихід із системи, зміна користувача). */
  clear(): void {
    this.selfBooking.set(null);
    this.workspace.set(null);
    this.stats.set(null);
    this.groups.set(null);
    this.materials.set(null);
    this.unavailable.set(false);
    this.loaded.set(false);
    this.pending = null;
  }

  private async probe(): Promise<void> {
    const has = (p: string) => this.auth.hasPermission(p);
    const status = async (request: Promise<unknown>): Promise<number> => {
      try { await request; return 200; } catch (e) { return e instanceof HttpErrorResponse ? e.status : 0; }
    };
    const apply = (flag: { set(v: boolean | null): void }, code: number) => {
      if (code === 404) flag.set(false);
      else if (code === 200 || code === 503) flag.set(true);
      if (code === 503) this.unavailable.set(true);
    };
    if (has(PERMISSIONS.psychBookingSelf)) apply(this.selfBooking, await status(firstValueFrom(this.api.listPsychStaffPublic({}, quiet()))));
    if (has(PERMISSIONS.psychBookingSelf) && this.selfBooking() !== false) {
      const code = await status(firstValueFrom(this.api.listMyPsychGroups({}, quiet())));
      this.groups.set(code === 200);
    }
    if (has(PERMISSIONS.psychBookingSelf)) this.materials.set((await status(firstValueFrom(this.api.listMyPsychMaterials({}, quiet())))) === 200);
    if (has(PERMISSIONS.psychWorkspace)) apply(this.workspace, await status(firstValueFrom(this.api.getPsychDashboard({}, quiet()))));
    if (has(PERMISSIONS.psychStatsRead)) apply(this.stats, await status(firstValueFrom(this.api.getPsychStats({}, quiet()))));
    this.loaded.set(true);
  }
}
