import { ChangeDetectionStrategy, Component, OnDestroy, inject, input, model, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningTeamRowDto } from 'api';
import { UiButton, UiFormField } from 'ui';
import { Subject, Subscription, catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { quiet } from './development-common';

/** Вибір працівника за фрагментом ПІБ у межах області (`GET /development/team?q=`): повертає `personId`. */
@Component({
  selector: 'app-learner-picker',
  imports: [TranslocoPipe, UiFormField, UiButton],
  template: `
    <ui-form-field #f [label]="label()" [required]="true" [error]="error()">
      @if (personId()) {
        <div class="chosen" data-test="learner-chosen">
          <span>{{ name() }}</span>
          <button uiButton variant="ghost" size="sm" type="button" (click)="clear()" data-test="learner-clear">{{ 'development.picker.change' | transloco }}</button>
        </div>
      } @else {
        <input [id]="f.controlId" type="search" autocomplete="off" [placeholder]="'development.picker.learnerPlaceholder' | transloco"
               (input)="query$.next($any($event.target).value)" data-test="learner-input" />
        @if (results().length) {
          <ul class="results">
            @for (p of results(); track p.personId) {
              <li><button type="button" (click)="pick(p)" data-test="learner-option"><strong>{{ p.fullName }}</strong><span class="mute">{{ p.positionName ?? '' }}</span></button></li>
            }
          </ul>
        } @else if (asked() && !loading()) { <span class="mute small">{{ 'development.picker.learnerNone' | transloco }}</span> }
      }
    </ui-form-field>
  `,
  styles: `
    :host { display: block; }
    .chosen { display: flex; align-items: center; gap: 8px; min-height: 34px; font-size: 13px; }
    .results { list-style: none; margin: 4px 0 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; background: var(--ui-bg); max-height: 180px; overflow: auto; }
    .results button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); display: flex; gap: 8px; }
    .results button:hover { background: var(--ui-bg-3); }
    .mute { color: var(--ui-mute); } .small { font-size: 12px; }
    input { width: 100%; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LearnerPicker implements OnDestroy {
  private readonly api = inject(DevelopmentService);
  readonly label = input.required<string>();
  readonly error = input('');
  readonly personId = model('');
  readonly picked = output<LearningTeamRowDto>();
  readonly query$ = new Subject<string>();
  protected readonly name = signal('');
  protected readonly results = signal<LearningTeamRowDto[]>([]);
  protected readonly loading = signal(false);
  protected readonly asked = signal(false);
  private readonly sub: Subscription = this.query$.pipe(
    debounceTime(250), distinctUntilChanged(),
    switchMap((q) => {
      if (q.trim().length < 2) { this.asked.set(false); return of(null); }
      this.loading.set(true);
      return this.api.listLearningTeam({ q: q.trim() }, quiet()).pipe(catchError(() => of(null)));
    }),
  ).subscribe((p) => { this.results.set(p?.items ?? []); this.loading.set(false); this.asked.set(p !== null); });

  ngOnDestroy(): void { this.sub.unsubscribe(); }

  protected pick(p: LearningTeamRowDto): void {
    this.name.set(p.fullName);
    this.personId.set(p.personId);
    this.results.set([]);
    this.picked.emit(p);
  }

  protected clear(): void { this.personId.set(''); this.name.set(''); this.asked.set(false); }
}
