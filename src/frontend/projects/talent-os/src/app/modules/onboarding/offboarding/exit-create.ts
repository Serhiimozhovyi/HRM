import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ExitEmploymentDto, ExitPersonHitDto, OffboardingService } from 'api';
import { Subject, catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ONBOARDING_STYLES } from '../common';
import { PersonPicker } from '../person-picker';
import { OffboardingFeatures } from './offboarding-features';

/**
 * Нова справа звільнення: пошук працівника в копії 1С, вибір трудових відносин, останній день, дата заяви, керівник (за потреби) і категорія.
 * Обліковий запис працівника й керівник підставляються бекендом з активної справи адаптації, якщо вона є.
 */
@Component({
  selector: 'app-exit-create',
  imports: [UiDateInput, ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiButton, UiStatusBadge, PersonPicker, KyivDatePipe],
  template: `
    <ui-page-header [title]="'offboarding.create.title' | transloco" [subtitle]="'offboarding.create.subtitle' | transloco" [crumbs]="'offboarding.list.title' | transloco" />
    <div class="card form">
      <section class="stack" data-test="create-person">
        <h2>{{ 'offboarding.create.person' | transloco }}</h2>
        @if (person(); as p) {
          <div class="chosen" data-test="person-chosen">
            <strong>{{ p.fullName }}</strong>
            <span class="ui-mute">{{ p.positionName }} @if (p.departmentName) { · {{ p.departmentName }} }</span>
            <button uiButton variant="ghost" size="sm" type="button" (click)="resetPerson()" data-test="person-change">{{ 'onboarding.person.change' | transloco }}</button>
          </div>
        } @else {
          <ui-form-field #sq [label]="'offboarding.create.search' | transloco" [hint]="'offboarding.create.searchHint' | transloco">
            <input [id]="sq.controlId" type="search" autocomplete="off" (input)="query$.next($any($event.target).value)" data-test="person-search" />
          </ui-form-field>
          @if (hits().length) {
            <ul class="results" data-test="person-results">
              @for (h of hits(); track h.personId) {
                <li><button type="button" (click)="pickPerson(h)" data-test="person-option">
                  <strong>{{ h.fullName }}</strong><span class="ui-mute"> {{ h.positionName }} @if (h.departmentName) { · {{ h.departmentName }} }</span></button></li>
              }
            </ul>
          } @else if (asked() && !searching()) { <span class="ui-mute small">{{ 'offboarding.create.none' | transloco }}</span> }
        }
      </section>

      @if (person()) {
        <section class="stack" data-test="create-employments">
          <h2>{{ 'offboarding.create.employment' | transloco }}</h2>
          @if (employments().length === 0 && employmentsLoaded()) { <span class="ui-mute small">{{ 'offboarding.create.noEmployments' | transloco }}</span> }
          @for (e of employments(); track e.employmentId) {
            <label class="emp" [class.on]="employmentId() === e.employmentId" [class.off]="e.hasActiveCase" data-test="employment-option">
              <input type="radio" name="employment" [value]="e.employmentId" [disabled]="e.hasActiveCase" [checked]="employmentId() === e.employmentId" (change)="employmentId.set(e.employmentId)" />
              <span class="grow"><strong>{{ e.positionName }}</strong> · {{ e.departmentName }}
                <span class="ui-mute"> {{ 'offboarding.create.since' | transloco }} <span class="ui-mono">{{ e.startDate | kyivDate }}</span>
                  @if (e.endDate) { · {{ 'offboarding.create.until' | transloco }} <span class="ui-mono">{{ e.endDate | kyivDate }}</span> }</span></span>
              @if (e.hasActiveCase) { <ui-status-badge tone="warn">{{ 'offboarding.create.hasCase' | transloco }}</ui-status-badge> }
            </label>
          }
        </section>
      }

      @if (employmentId()) {
        <form class="stack" [formGroup]="form" (ngSubmit)="submit()" novalidate data-test="create-form">
          <h2>{{ 'offboarding.create.dates' | transloco }}</h2>
          <div class="two">
            <ui-form-field #ld [label]="'offboarding.edit.lastDay' | transloco" [required]="true" [hint]="'offboarding.edit.lastDayHint' | transloco" [error]="lastDayError()">
              <ui-date-input [inputId]="ld.controlId" formControlName="lastDay" data-test="create-last-day" />
            </ui-form-field>
            <ui-form-field #nd [label]="'offboarding.edit.noticeDate' | transloco">
              <ui-date-input [inputId]="nd.controlId" formControlName="noticeDate" data-test="create-notice" />
            </ui-form-field>
          </div>
          <ui-form-field #rc [label]="'offboarding.create.category' | transloco" [hint]="'offboarding.create.categoryHint' | transloco">
            <select [id]="rc.controlId" formControlName="reasonCategory" data-test="create-category">
              <option value="">—</option>
              @for (c of categories(); track c) { <option [value]="c">{{ 'offboarding.categories.' + c | transloco }}</option> }
            </select>
          </ui-form-field>
          <app-person-picker [label]="'offboarding.edit.manager' | transloco" [hint]="'offboarding.create.managerHint' | transloco" [(userId)]="managerUserId" />
          <app-person-picker [label]="'offboarding.edit.leaver' | transloco" [hint]="'offboarding.create.leaverHint' | transloco" [(userId)]="leaverUserId" />
          <div class="row">
            <button uiButton variant="primary" type="submit" [disabled]="saving()" data-test="create-submit">{{ 'offboarding.create.submit' | transloco }}</button>
            <a uiButton variant="ghost" routerLink="/offboarding">{{ 'app.cancel' | transloco }}</a>
          </div>
        </form>
      }
    </div>
  `,
  styles: `${ONBOARDING_STYLES}
    .form { max-width: 680px; gap: 18px; }
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
    .chosen { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; min-height: 34px; }
    .results { list-style: none; margin: 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; background: var(--ui-bg); max-height: 220px; overflow: auto; }
    .results button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); }
    .results button:hover { background: var(--ui-bg-3); }
    .emp { display: flex; gap: 10px; align-items: center; border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 8px 12px; cursor: pointer; }
    .emp.on { border-color: var(--ui-acc); background: var(--ui-acc-2); }
    .emp.off { opacity: 0.6; cursor: not-allowed; }
    .small { font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitCreate implements OnInit {
  private readonly api = inject(OffboardingService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly features = inject(OffboardingFeatures);

  protected readonly query$ = new Subject<string>();
  protected readonly hits = signal<ExitPersonHitDto[]>([]);
  protected readonly asked = signal(false);
  protected readonly searching = signal(false);
  protected readonly person = signal<ExitPersonHitDto | null>(null);
  protected readonly employments = signal<ExitEmploymentDto[]>([]);
  protected readonly employmentsLoaded = signal(false);
  protected readonly employmentId = signal<string | null>(null);
  protected readonly managerUserId = signal<string | null>(null);
  protected readonly leaverUserId = signal<string | null>(null);
  protected readonly categories = signal<string[]>([]);
  protected readonly saving = signal(false);
  private readonly submitted = signal(false);

  protected readonly form = new FormGroup({
    lastDay: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    noticeDate: new FormControl('', { nonNullable: true }),
    reasonCategory: new FormControl('', { nonNullable: true }),
  });

  ngOnInit(): void {
    void this.features.load().then(() => this.categories.set(this.features.reference()?.categories ?? []));
    this.query$.pipe(
      debounceTime(250), distinctUntilChanged(),
      switchMap((q) => {
        if (q.trim().length < 2) { this.asked.set(false); return of<ExitPersonHitDto[]>([]); }
        this.searching.set(true);
        return this.api.searchExitPeople({ q }).pipe(catchError(() => of<ExitPersonHitDto[]>([])));
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((list) => { this.hits.set(list); this.searching.set(false); this.asked.set(true); });
  }

  protected lastDayError(): string { return this.submitted() && !this.form.controls.lastDay.value ? this.i18n.translate('app.required') : ''; }

  protected pickPerson(p: ExitPersonHitDto): void {
    this.person.set(p);
    this.hits.set([]);
    this.employmentsLoaded.set(false);
    this.api.listExitEmployments({ personId: p.personId }).subscribe({
      next: (list) => {
        this.employments.set(list);
        this.employmentsLoaded.set(true);
        const free = list.filter((e) => !e.hasActiveCase);
        this.employmentId.set(free.length === 1 ? free[0].employmentId : null);
      },
      error: () => this.employmentsLoaded.set(true),
    });
  }

  protected resetPerson(): void {
    this.person.set(null);
    this.employments.set([]);
    this.employmentId.set(null);
    this.asked.set(false);
  }

  protected submit(): void {
    this.submitted.set(true);
    const employmentId = this.employmentId();
    if (!employmentId || this.form.invalid || this.saving()) return;
    const v = this.form.getRawValue();
    this.saving.set(true);
    this.api.createExitCase({
      body: {
        employmentId, lastDay: v.lastDay, noticeDate: v.noticeDate || null, reasonCategory: v.reasonCategory || null, managerUserId: this.managerUserId(),
        leaverUserId: this.leaverUserId(),
      },
    }).subscribe({
      next: (c) => { this.toast.success(this.i18n.translate('offboarding.create.done')); void this.router.navigate(['/offboarding', c.id]); },
      error: () => this.saving.set(false),
    });
  }
}
