import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HttpErrorResponse } from '@angular/common/http';
import { CandidateDto, CandidateMatchDto, RecruitingService, SourceDto, VacancyDto } from 'api';
import { Observable, of, switchMap } from 'rxjs';
import { UiButton, UiFormField, UiPageHeader, UiToastService, UiDateInput } from 'ui';
import { MatchPanel } from './match-panel';

const todayKyiv = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date());

/** «Новий кандидат»: форма, резюме, перевірка збігів до збереження; з `?vacancyId=` — одразу додає на вакансію. */
@Component({
  selector: 'app-candidate-form',
  imports: [UiDateInput, ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiButton, MatchPanel],
  template: `
    <ui-page-header [title]="'candidates.form.title' | transloco" [crumbs]="'candidates.title' | transloco" />
    <form class="form" [formGroup]="form" (ngSubmit)="submit()" novalidate>
      @if (matches().length > 0) {
        <app-match-panel [matches]="matches()" (useExisting)="useExisting($event)" (createNew)="create()" />
      }
      @if (duplicate()) {
        <section class="duplicate" role="alert" data-test="duplicate-panel">
          <h2>{{ 'candidates.duplicate.title' | transloco }}</h2>
          <p>{{ 'candidates.duplicate.text' | transloco }}</p>
          @if (!vacancyId()) {
            <ui-form-field #dv [label]="'candidates.duplicate.vacancy' | transloco">
              <select [id]="dv.controlId" [value]="duplicateVacancy()" (change)="duplicateVacancy.set($any($event.target).value)" data-test="duplicate-vacancy">
                <option value="">{{ 'candidates.duplicate.vacancyPlaceholder' | transloco }}</option>
                @for (v of openVacancies(); track v.id) { <option [value]="v.id">{{ v.title }}, {{ v.departmentName }}</option> }
              </select>
            </ui-form-field>
            @if (openVacancies().length === 0) { <p class="ui-mute">{{ 'candidates.duplicate.noVacancies' | transloco }}</p> }
          }
          <button uiButton variant="primary" type="button" [disabled]="saving() || !(vacancyId() || duplicateVacancy())"
            (click)="addByContact()" data-test="add-by-contact">{{ 'candidates.duplicate.add' | transloco }}</button>
        </section>
      }
      <ui-form-field #fn [label]="'candidates.form.fullName' | transloco" [required]="true" [error]="err('fullName')">
        <input [id]="fn.controlId" formControlName="fullName" autocomplete="off" data-test="full-name" />
      </ui-form-field>
      <ui-form-field #em [label]="'candidates.form.email' | transloco" [error]="err('email')">
        <input [id]="em.controlId" formControlName="email" type="email" autocomplete="off" data-test="email" />
      </ui-form-field>
      <ui-form-field #ph [label]="'candidates.form.phones' | transloco" [hint]="'candidates.form.phonesHint' | transloco">
        <input [id]="ph.controlId" formControlName="phones" autocomplete="off" data-test="phones" />
      </ui-form-field>
      <ui-form-field #ct [label]="'candidates.form.city' | transloco">
        <input [id]="ct.controlId" formControlName="city" />
      </ui-form-field>
      <ui-form-field #src [label]="'candidates.form.source' | transloco" [required]="true" [error]="err('sourceCode')">
        <select [id]="src.controlId" formControlName="sourceCode" data-test="source">
          <option value="">{{ 'candidates.form.sourcePlaceholder' | transloco }}</option>
          @for (s of sources(); track s.code) { <option [value]="s.code">{{ s.name }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #cs [label]="'candidates.form.consent' | transloco" [required]="true" [hint]="'candidates.form.consentHint' | transloco">
        <ui-date-input [inputId]="cs.controlId" formControlName="consentGivenOn" />
      </ui-form-field>
      <ui-form-field #fl [label]="'candidates.form.resume' | transloco" [hint]="'candidates.form.resumeHint' | transloco">
        <input [id]="fl.controlId" type="file" accept=".pdf,.doc,.docx,.rtf,.odt,.jpg,.jpeg,.png" (change)="pick($event)" data-test="resume" />
      </ui-form-field>

      <div class="row">
        <button uiButton variant="primary" type="submit" [disabled]="saving()" data-test="save">{{ 'candidates.form.save' | transloco }}</button>
        <a uiButton variant="ghost" [routerLink]="vacancyId() ? ['/recruiting/vacancies', vacancyId()] : ['/recruiting/candidates']">
          {{ 'app.cancel' | transloco }}
        </a>
      </div>
    </form>
  `,
  styles: `
    .form { display: flex; flex-direction: column; gap: 14px; max-width: 640px; }
    .row { display: flex; gap: 8px; }
    .duplicate { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); background: var(--ui-bg-2); padding: 12px 14px; display: flex; flex-direction: column; gap: 10px; }
    .duplicate h2 { font-size: 13px; font-weight: 600; margin: 0; }
    .duplicate p { margin: 0; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidateForm implements OnInit {
  /** Query-параметр `vacancyId` (withComponentInputBinding). */
  readonly vacancyId = input<string | undefined>(undefined);

  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly sources = signal<SourceDto[]>([]);
  protected readonly matches = signal<CandidateMatchDto[]>([]);
  protected readonly saving = signal(false);
  /** Створення відхилено 409 `candidate_possible_duplicate`: пропонуємо додати наявного кандидата на вакансію за контактом. */
  protected readonly duplicate = signal(false);
  protected readonly openVacancies = signal<VacancyDto[]>([]);
  protected readonly duplicateVacancy = signal('');
  private file: File | null = null;
  private submitted = false;

  protected readonly form = new FormGroup({
    fullName: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    email: new FormControl('', { nonNullable: true, validators: [Validators.email] }),
    phones: new FormControl('', { nonNullable: true }),
    city: new FormControl('', { nonNullable: true }),
    sourceCode: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    consentGivenOn: new FormControl(todayKyiv(), { nonNullable: true, validators: [Validators.required] }),
  });

  ngOnInit(): void {
    this.api.listSources().subscribe((s) => this.sources.set(s));
    // Зміна даних скидає панель збігів: перевіряємо знову при наступному збереженні.
    this.form.valueChanges.subscribe(() => { this.matches.set([]); this.duplicate.set(false); });
  }

  protected err(name: 'fullName' | 'email' | 'sourceCode'): string {
    const c = this.form.controls[name];
    if (!(c.touched || this.submitted) || c.valid) return '';
    return this.i18n.translate(c.hasError('email') ? 'candidates.form.emailInvalid' : 'app.required');
  }

  protected pick(e: Event): void {
    this.file = (e.target as HTMLInputElement).files?.[0] ?? null;
  }

  private phones(): string[] {
    return this.form.controls.phones.value.split(/[,;\n]/).map((p) => p.trim()).filter(Boolean);
  }

  protected submit(): void {
    this.submitted = true;
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving()) return;
    const v = this.form.getRawValue();
    this.saving.set(true);
    this.api.matchCandidates({ body: { fullName: v.fullName.trim(), email: v.email.trim() || null, phones: this.phones() } }).subscribe({
      next: (m) => {
        this.saving.set(false);
        if (m.length > 0) this.matches.set(m);
        else this.create();
      },
      error: () => this.saving.set(false),
    });
  }

  /** «Новий кандидат»: зберегти без повторної перевірки збігів. */
  protected create(): void {
    if (this.form.invalid || this.saving()) return;
    const v = this.form.getRawValue();
    this.saving.set(true);
    this.api.createCandidate({
      body: {
        fullName: v.fullName.trim(), email: v.email.trim() || null, phones: this.phones(), city: v.city.trim() || null,
        sourceCode: v.sourceCode, consentGivenOn: v.consentGivenOn,
      },
    }).pipe(switchMap((c) => this.finish(c))).subscribe({
      next: (c) => this.done(c.id),
      error: (e: unknown) => {
        this.saving.set(false);
        if (e instanceof HttpErrorResponse && e.status === 409 && (e.error as { code?: string } | null)?.code === 'candidate_possible_duplicate')
          this.offerByContact();
      },
    });
  }

  private offerByContact(): void {
    this.duplicate.set(true);
    if (!this.vacancyId() && this.openVacancies().length === 0)
      this.api.listVacancies().subscribe((v) => this.openVacancies.set(v.filter((x) => x.status === 'open')));
  }

  /** «Додати на вакансію за контактом»: наявний кандидат (будь-якої області) отримує заявку у вашому підрозділі. */
  protected addByContact(): void {
    const vid = this.vacancyId() || this.duplicateVacancy();
    if (!vid || this.saving()) return;
    const v = this.form.getRawValue();
    this.saving.set(true);
    const phone = this.phones()[0] ?? null;
    this.api.applyCandidateByContact({ id: vid, body: { email: v.email.trim() || null, phone, sendLetter: true } }).pipe(
      switchMap((a) => this.file
        ? this.api.uploadCandidateFile({ id: a.candidateId, kind: 'resume', body: { file: this.file } }).pipe(switchMap(() => of(a)))
        : of(a)),
    ).subscribe({
      next: () => {
        this.saving.set(false);
        this.toast.success(this.i18n.translate('candidates.duplicate.done'));
        void this.router.navigate(['/recruiting/vacancies', vid]);
      },
      error: () => this.saving.set(false),
    });
  }

  /** «Це той самий»: використати наявного — резюме додається йому, а за наявності вакансії він отримує заявку. */
  protected useExisting(m: CandidateMatchDto): void {
    if (this.saving()) return;
    this.saving.set(true);
    this.finish({ id: m.id } as CandidateDto).subscribe({
      next: (c) => this.done(c.id),
      error: () => this.saving.set(false),
    });
  }

  private finish(c: CandidateDto): Observable<CandidateDto> {
    const upload$ = this.file
      ? this.api.uploadCandidateFile({ id: c.id, kind: 'resume', body: { file: this.file } })
      : of(null);
    return (upload$ as Observable<unknown>).pipe(
      switchMap(() => {
        const vid = this.vacancyId();
        return vid ? this.api.applyCandidate({ id: vid, body: { candidateId: c.id, sendLetter: true } }) : of(null);
      }),
      switchMap(() => of(c)),
    );
  }

  private done(candidateId: string): void {
    this.saving.set(false);
    this.toast.success(this.i18n.translate('candidates.form.saved'));
    const vid = this.vacancyId();
    void this.router.navigate(vid ? ['/recruiting/vacancies', vid] : ['/recruiting/candidates', candidateId]);
  }
}
