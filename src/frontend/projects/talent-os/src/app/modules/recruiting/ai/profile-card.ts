import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ProfileDto, RecruitingService } from 'api';
import { UiAiBadge, UiButton, UiFormField, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ResumeKey, fromText, toText } from './resume-format';

const LIST_KEYS = ['skills', 'languages', 'experience', 'education'] as const satisfies readonly ResumeKey[];

/**
 * Профіль кандидата (досвід, навички, мови, освіта). Ручне редагування працює без AI (ADR-0011):
 * AI лише пропонує початкові значення, позначка «AI» лишається, поки профіль не заповнено вручну з нуля.
 */
@Component({
  selector: 'app-profile-card',
  imports: [ReactiveFormsModule, TranslocoPipe, UiButton, UiFormField, UiAiBadge, KyivDatePipe],
  template: `
    <section class="card" data-test="profile-card">
      <header>
        <h2>{{ 'ai.profile.title' | transloco }}</h2>
        @if (profile(); as p) {
          @if (p.source === 'ai' || p.source === 'ai_edited') {
            <ui-ai-badge [tooltip]="'ai.badgeTitle' | transloco: { model: p.model || '—', time: (p.updatedAt | kyivDate: true) }" />
          }
        }
        @if (canWrite && !editing()) {
          <button uiButton size="sm" type="button" (click)="edit()" data-test="profile-edit">{{ 'ai.profile.edit' | transloco }}</button>
        }
      </header>
      @if (editing()) {
        <form [formGroup]="form" (ngSubmit)="save()" novalidate>
          <ui-form-field #s [label]="'ai.profile.summary' | transloco">
            <textarea [id]="s.controlId" formControlName="summary" rows="3" data-test="profile-summary"></textarea>
          </ui-form-field>
          <ui-form-field #y [label]="'ai.profile.totalExperienceYears' | transloco">
            <input [id]="y.controlId" formControlName="years" inputmode="decimal" data-test="profile-years" />
          </ui-form-field>
          <ui-form-field #sk [label]="'ai.profile.skills' | transloco" [hint]="'ai.profile.hintLines' | transloco">
            <textarea [id]="sk.controlId" formControlName="skills" rows="3" data-test="profile-skills"></textarea>
          </ui-form-field>
          <ui-form-field #l [label]="'ai.profile.languages' | transloco" [hint]="'ai.profile.hintLanguages' | transloco">
            <textarea [id]="l.controlId" formControlName="languages" rows="2" data-test="profile-languages"></textarea>
          </ui-form-field>
          <ui-form-field #ex [label]="'ai.profile.experience' | transloco" [hint]="'ai.profile.hintExperience' | transloco">
            <textarea [id]="ex.controlId" formControlName="experience" rows="4" data-test="profile-experience"></textarea>
          </ui-form-field>
          <ui-form-field #ed [label]="'ai.profile.education' | transloco" [hint]="'ai.profile.hintEducation' | transloco">
            <textarea [id]="ed.controlId" formControlName="education" rows="2" data-test="profile-education"></textarea>
          </ui-form-field>
          <div class="row">
            <button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="profile-save">{{ 'app.save' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="editing.set(false)">{{ 'app.cancel' | transloco }}</button>
          </div>
        </form>
      } @else if (profile(); as p) {
        @if (!p.exists) {
          <p class="ui-mute" data-test="profile-empty">{{ 'ai.profile.empty' | transloco }}</p>
        } @else {
          <dl>
            @for (r of view(); track r.key) {
              <dt>{{ 'ai.profile.' + r.key | transloco }}</dt><dd class="pre">{{ r.text }}</dd>
            }
          </dl>
        }
      }
    </section>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    header { display: flex; align-items: center; gap: 10px; } h2 { font-size: 14px; font-weight: 600; flex: 1; }
    dl { display: grid; grid-template-columns: 160px 1fr; gap: 8px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; }
    .pre { white-space: pre-line; overflow-wrap: anywhere; }
    form { display: flex; flex-direction: column; gap: 10px; } textarea, input { width: 100%; font: inherit; }
    .row { display: flex; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProfileCard {
  readonly candidateId = input.required<string>();
  /** Змінюється ззовні (наприклад, після прийняття пропозиції AI), щоб перечитати профіль. */
  readonly version = input(0);

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly canWrite = inject(AuthService).hasPermission(PERMISSIONS.candidateWrite);
  protected readonly profile = signal<ProfileDto | null>(null);
  protected readonly editing = signal(false);
  protected readonly busy = signal(false);
  protected readonly form = new FormGroup({
    summary: new FormControl('', { nonNullable: true }),
    years: new FormControl('', { nonNullable: true }),
    skills: new FormControl('', { nonNullable: true }),
    languages: new FormControl('', { nonNullable: true }),
    experience: new FormControl('', { nonNullable: true }),
    education: new FormControl('', { nonNullable: true }),
  });

  protected readonly view = computed(() => {
    const p = this.profile();
    if (!p) return [];
    const rows: { key: ResumeKey; text: string }[] = [
      { key: 'summary', text: p.summary ?? '' },
      { key: 'totalExperienceYears', text: p.totalExperienceYears == null ? '' : String(p.totalExperienceYears) },
      ...LIST_KEYS.map((key) => ({ key: key as ResumeKey, text: toText(key, p[key]) })),
    ];
    return rows.filter((r) => r.text !== '');
  });

  constructor() {
    effect(() => { this.version(); untracked(() => { if (!this.editing()) this.load(); }); });
  }

  private load(): void { this.api.getCandidateProfile({ id: this.candidateId() }).subscribe((p) => this.profile.set(p)); }

  protected edit(): void {
    const p = this.profile();
    this.form.reset({
      summary: p?.summary ?? '', years: p?.totalExperienceYears == null ? '' : String(p.totalExperienceYears),
      skills: toText('skills', p?.skills), languages: toText('languages', p?.languages),
      experience: toText('experience', p?.experience), education: toText('education', p?.education),
    });
    this.editing.set(true);
  }

  protected save(): void {
    if (this.busy()) return;
    const v = this.form.getRawValue();
    this.busy.set(true);
    this.api.putCandidateProfile({
      id: this.candidateId(),
      body: {
        summary: v.summary.trim() || null,
        totalExperienceYears: fromText('totalExperienceYears', v.years) as number | null,
        skills: fromText('skills', v.skills) as string[],
        languages: fromText('languages', v.languages) as never,
        experience: fromText('experience', v.experience) as never,
        education: fromText('education', v.education) as never,
      },
    }).subscribe({
      next: (p) => { this.busy.set(false); this.profile.set(p); this.editing.set(false); this.toast.success(this.i18n.translate('ai.profile.saved')); },
      error: () => this.busy.set(false),
    });
  }
}
