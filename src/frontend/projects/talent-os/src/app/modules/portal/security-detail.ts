import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PortalService, QuestionnaireTemplate, RecruitingService, SecurityCheckDto, SecuritySectionDto } from 'api';
import { QSection, UiQuestionnaireView } from 'questionnaire';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { QuestionnaireTemplates, fieldErrors, sectionsOf, statusTone } from './questionnaire-common';
import { QuestionnaireDocuments } from './questionnaire-documents';

export const CONCLUSIONS = ['recommended', 'conditional', 'not_recommended'] as const;

/**
 * Служба безпеки: розділ IV анкети (родина, перевірка) й документи кандидата, історія висновків і форма нового
 * висновку (`recruiting.security-check.write`). Інших розділів тут немає: бекенд їх не віддає.
 */
@Component({
  selector: 'app-security-detail',
  imports: [
    ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiStatusBadge, UiQuestionnaireView,
    HasPermissionDirective, KyivDatePipe, QuestionnaireDocuments,
  ],
  template: `
    @if (content(); as c) {
      <ui-page-header [title]="c.candidateName ?? c.vacancyTitle" [crumbs]="'questionnaire.security.listTitle' | transloco"
                      [subtitle]="c.candidateName ? c.vacancyTitle + ', ' + c.departmentName : c.departmentName">
        <ui-status-badge [tone]="tone()">{{ 'questionnaire.status.' + c.status | transloco }}</ui-status-badge>
        <a uiButton routerLink="/security/questionnaires">{{ 'app.back' | transloco }}</a>
      </ui-page-header>

      <div class="grid">
        <section class="card wide" data-test="security-section">
          <h2>{{ section()?.title }}</h2>
          @if (section(); as s) { <ui-questionnaire-view [section]="s" [data]="c.data" [corrections]="paths()" [labels]="labels()" /> }
        </section>

        @for (x of securityFieldSections(); track x.section.id) {
          <section class="card wide" [attr.data-test]="'security-fields-' + x.section.id">
            <h2>{{ x.section.title }}</h2>
            <ui-questionnaire-view [section]="x.section" [data]="x.data" [corrections]="[]" [labels]="labels()" />
          </section>
        }

        <section class="card">
          <h2>{{ 'questionnaire.detail.documents' | transloco }}</h2>
          <app-questionnaire-documents [documents]="c.documents" />
        </section>

        <section class="card">
          <h2>{{ 'questionnaire.security.history' | transloco }}</h2>
          @for (h of history(); track h.id) {
            <p data-test="check">
              <ui-status-badge [tone]="h.conclusion === 'recommended' ? 'ok' : h.conclusion === 'conditional' ? 'warn' : 'bad'">
                {{ 'questionnaire.security.conclusions.' + h.conclusion | transloco }}
              </ui-status-badge>
              {{ h.byName }}, <span class="ui-mono">{{ h.at | kyivDate: true }}</span>
              @if (h.comment) { <br /><span class="ui-mute">{{ h.comment }}</span> }
            </p>
          } @empty { <p class="ui-mute" data-test="no-checks">{{ 'questionnaire.security.noChecks' | transloco }}</p> }
        </section>

        <section class="card wide" *hasPermission="perms.securityCheckWrite">
          <h2>{{ 'questionnaire.security.newConclusion' | transloco }}</h2>
          <form [formGroup]="checkForm" (ngSubmit)="record(c.applicationId)" class="stack" novalidate>
            <ui-form-field #cf [label]="'questionnaire.security.conclusion' | transloco" [required]="true" [error]="conclusionMissing() ? ('questionnaire.security.chooseConclusion' | transloco) : ''">
              <select [id]="cf.controlId" formControlName="conclusion" data-test="conclusion">
                <option value="" disabled>{{ 'questionnaire.security.chooseConclusion' | transloco }}</option>
                @for (k of conclusions; track k) { <option [value]="k">{{ 'questionnaire.security.conclusions.' + k | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #cm [label]="'questionnaire.security.comment' | transloco" [error]="commentError()"
                           [hint]="'questionnaire.security.commentHint' | transloco" [required]="needsComment()">
              <textarea [id]="cm.controlId" formControlName="comment" rows="3" maxlength="2000" data-test="comment"></textarea>
            </ui-form-field>
            <div class="row"><button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="record">{{ 'questionnaire.security.record' | transloco }}</button></div>
          </form>
        </section>
      </div>
    }
  `,
  styles: `
    .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; max-width: 1040px; align-items: start; }
    .wide { grid-column: 1 / -1; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; }
    .stack { display: flex; flex-direction: column; gap: 10px; max-width: 640px; }
    .row { display: flex; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SecurityDetail implements OnInit {
  readonly id = input.required<string>();

  private readonly portal = inject(PortalService);
  private readonly recruiting = inject(RecruitingService);
  private readonly templates = inject(QuestionnaireTemplates);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly conclusions = CONCLUSIONS;
  protected readonly content = signal<SecuritySectionDto | null>(null);
  protected readonly history = signal<SecurityCheckDto[]>([]);
  private readonly template = signal<QuestionnaireTemplate | null>(null);
  protected readonly busy = signal(false);
  protected readonly serverError = signal('');
  protected readonly checkForm = new FormGroup({
    conclusion: new FormControl<string>('', { nonNullable: true }),
    comment: new FormControl('', { nonNullable: true }),
  });
  /** Для «не рекомендовано» й «умовно» коментар обов'язковий (так само перевіряє бекенд). */
  protected readonly showCommentError = signal(false);

  protected readonly section = computed<QSection | null>(() => {
    const id = this.content()?.sectionId;
    return sectionsOf(this.template()).find((s) => s.id === id) ?? null;
  });
  /** Поля securityOnly інших розділів (відомості про судимість) разом із полями, від яких вони залежать («так/ні»). */
  protected readonly securityFieldSections = computed(() => {
    const values = (this.content()?.securityFields ?? {}) as Record<string, Record<string, unknown>>;
    return sectionsOf(this.template())
      .filter((s) => !s.securityOnly && values[s.id])
      .map((s) => ({ section: { ...s, fields: s.fields.filter((f) => f.key in values[s.id]) }, data: values[s.id] }))
      .filter((x) => x.section.fields.length > 0);
  });
  protected readonly tone = computed(() => statusTone(this.content()?.status ?? ''));
  protected readonly paths = computed(() => (this.content()?.corrections ?? []).map((c) => c.path));
  protected readonly labels = computed(() => {
    const t = (k: string) => this.i18n.translate(k);
    return {
      add: '', remove: '', record: t('form.record'), choose: '', yes: t('app.yes'), no: t('app.no'),
      empty: t('form.empty'), corrected: t('questionnaire.detail.corrected'),
    };
  });

  /** Стартове рішення порожнє (F-103): висновок обирається явно, без попереднього «рекомендовано». */
  protected needsComment(): boolean { const c = this.checkForm.controls.conclusion.value; return c !== '' && c !== 'recommended'; }
  protected conclusionMissing(): boolean { return this.showCommentError() && !this.checkForm.controls.conclusion.value; }
  protected commentError(): string {
    if (this.serverError()) return this.serverError();
    return this.showCommentError() && this.needsComment() && !this.checkForm.controls.comment.value.trim()
      ? this.i18n.translate('questionnaire.security.commentRequired') : '';
  }

  ngOnInit(): void {
    this.portal.getQuestionnaireSecuritySection({ id: this.id() }).subscribe((c) => {
      this.templates.get('security', Number(c.templateVersion)).subscribe((t) => this.template.set(t));
      this.content.set(c);
      this.loadHistory(c.applicationId);
    });
  }

  private loadHistory(applicationId: string): void {
    this.recruiting.listSecurityChecks({ id: applicationId }).subscribe((h) => this.history.set(h));
  }

  protected record(applicationId: string): void {
    this.showCommentError.set(true);
    this.serverError.set('');
    const v = this.checkForm.getRawValue();
    const comment = v.comment.trim();
    if (!v.conclusion) return;
    if (v.conclusion !== 'recommended' && !comment) return;
    if (this.busy()) return;
    this.busy.set(true);
    this.recruiting.recordSecurityCheck({ id: applicationId, body: { conclusion: v.conclusion, comment: comment || null } }).subscribe({
      next: () => {
        this.busy.set(false);
        this.showCommentError.set(false);
        this.checkForm.reset({ conclusion: '', comment: '' });
        this.toast.success(this.i18n.translate('questionnaire.security.recorded'));
        this.loadHistory(applicationId);
      },
      error: (e) => { this.busy.set(false); this.serverError.set(Object.values(fieldErrors(e)).flat()[0] ?? ''); },
    });
  }
}
