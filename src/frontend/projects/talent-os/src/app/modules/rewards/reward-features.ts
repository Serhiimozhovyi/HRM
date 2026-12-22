import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CompensationService } from 'api';
import { firstValueFrom } from 'rxjs';
import { quiet } from '../hr-control/control-common';

/** «Ваша загальна винагорода» (БВ-10): тогл `comp.rewards` вимкнено — 404 і жодних посилань; `hasOwn` — мені вже щось надіслано. */
@Injectable({ providedIn: 'root' })
export class RewardFeatures {
  private readonly api = inject(CompensationService);
  private readonly state = signal<{ on: boolean; own: boolean } | null>(null);
  readonly on = computed(() => this.state()?.on === true);
  readonly hasOwn = computed(() => this.state()?.own === true);
  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.probe();
    return this.pending;
  }

  private async probe(): Promise<void> {
    try {
      const mine = await firstValueFrom(this.api.listMyRewards({}, quiet()));
      this.state.set({ on: true, own: mine.length > 0 });
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.state.set({ on: false, own: false });
    }
  }
}
