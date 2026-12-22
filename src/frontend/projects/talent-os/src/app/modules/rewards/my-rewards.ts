import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { CompensationService, MyRewardDetailsDto, MyRewardDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { quiet } from '../hr-control/control-common';
import { RewardFigures } from './reward-figures';

/** «Моя винагорода»: повідомлення, які надіслав C&B саме цьому працівнику, за роками. */
@Component({
  selector: 'app-my-rewards',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiFormField, RewardFigures],
  template: `
    <ui-page-header [title]="'rewards.my.title' | transloco" [subtitle]="'rewards.my.subtitle' | transloco" />
    @switch (state()) {
      @case ('loading') { <p class="mute" role="status">{{ 'rewards.loading' | transloco }}</p> }
      @case ('off') { <ui-empty-state icon="info" [title]="'rewards.off' | transloco" data-test="my-rewards-off" /> }
      @case ('empty') { <ui-empty-state icon="info" [title]="'rewards.my.empty' | transloco" [description]="'rewards.my.emptyText' | transloco" data-test="my-rewards-empty" /> }
      @case ('error') {
        <ui-empty-state icon="alert" [title]="'rewards.failed' | transloco" data-test="my-rewards-error"><button uiButton type="button" (click)="load()">{{ 'rewards.retry' | transloco }}</button></ui-empty-state>
      }
    }
    @if (items().length > 1) {
      <ui-form-field #y [label]="'rewards.year' | transloco">
        <select [id]="y.controlId" (change)="open($any($event.target).value)" data-test="my-rewards-year">
          @for (i of items(); track i.id) { <option [value]="i.id" [selected]="i.id === shown()?.id">{{ i.year }}{{ sameYear(i) ? ' · ' + (i.sentAt | kyivDate) : '' }}</option> }
        </select>
      </ui-form-field>
    }
    @if (shown(); as r) {
      <section aria-labelledby="my-reward-title" data-test="my-reward">
        <h2 id="my-reward-title">{{ 'rewards.my.heading' | transloco: { year: r.year } }}</h2>
        <p class="mute">{{ r.positionName }} · {{ r.departmentName }}</p>
        <app-reward-figures [figures]="r.figures" />
        <p class="mute">{{ 'rewards.my.question' | transloco }}</p>
      </section>
    }
  `,
  styles: `
    section { max-width: 640px; border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 16px 20px; margin-top: 14px; }
    h2 { font-size: 16px; margin: 0 0 4px; }
    p { margin: 0 0 8px; }
    .mute { color: var(--ui-mute); font-size: 13px; }
    select { max-width: 240px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyRewards {
  private readonly api = inject(CompensationService);
  protected readonly state = signal<'loading' | 'ready' | 'off' | 'empty' | 'error'>('loading');
  protected readonly items = signal<MyRewardDto[]>([]);
  protected readonly shown = signal<MyRewardDetailsDto | null>(null);
  private seq = 0;

  constructor() { this.load(); }

  /** Два місця роботи за рік — два повідомлення: розрізняємо датою. */
  protected sameYear(i: MyRewardDto): boolean { return this.items().some((x) => x.id !== i.id && x.year === i.year); }

  protected load(): void {
    this.state.set('loading');
    this.api.listMyRewards({}, quiet()).subscribe({
      next: (l) => {
        this.items.set(l);
        if (l.length) this.open(l[0].id);
        else this.state.set('empty');
      },
      error: (e: unknown) => this.state.set(e instanceof HttpErrorResponse && e.status === 404 ? 'off' : 'error'),
    });
  }

  protected open(id: string): void {
    const at = ++this.seq;
    this.shown.set(null);
    this.state.set('loading');
    this.api.openMyReward({ id }, quiet()).subscribe({
      next: (r) => { if (at === this.seq) { this.shown.set(r); this.state.set('ready'); } },
      error: () => { if (at === this.seq) this.state.set('error'); },
    });
  }
}
