import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PortalService, QuestionnaireContentDto, QuestionnaireTemplate } from 'api';
import { QSection, SectionGroup, UiQuestionnaireField, UiQuestionnaireView, buildGroup, toPayload } from 'questionnaire';
import { UiButton, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { QuestionnaireTemplates, fieldErrors, saveBlob, sectionsOf, statusTone } from './questionnaire-common';
import { QuestionnaireDocuments } from './questionnaire-documents';

/**
 * Анкета для кадровика: розділи I–III (розділ IV — лише з правом служби безпеки; бекенд його не віддає без права),
 * поля Protected розшифровує бекенд, перегляд пишеться в журнал доступу; виправлення
 * очевидних помилок із позначкою «виправлено кадровиком», «Перевірено», експорт пакета для 1С і «Внесено в 1С».
 */
@Component({
  selector: 'app-questionnaire-detail',
  imports: [
    RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiIcon, UiStatusBadge, UiQuestionnaireField, UiQuestionnaireView,
    HasPermissionDirective, KyivDatePipe, QuestionnaireDocuments,
  ],
  template: `
    @if (content(); as c) {
      <ui-page-header [title]="c.status.vacancyTitle" [crumbs]="'questionnaire.list.title' | transloco" [subtitle]="c.status.departmentName">
        <ui-status-badge [tone]="tone()" data-test="detail-status">{{ 'questionnaire.status.' + c.status.status | transloco }}</ui-status-badge>
        <a uiButton [routerLink]="['/recruiting/applications', c.status.applicationId]" data-test="to-application">{{ 'questionnaire.detail.application' | transloco }}</a>
        @if (c.status.status !== 'sent' && c.status.status !== 'opened') {
          <a uiButton [routerLink]="['personal-sheet']" data-test="to-personal-sheet">{{ 'questionnaire.sheet.title' | transloco }}</a>
        }
        @if (c.status.status === 'submitted') {
          <button *hasPermission="perms.questionnaireVerify" uiButton variant="primary" type="button" [disabled]="busy()" (click)="verify()" data-test="verify">
            <ui-icon name="check" /> {{ 'questionnaire.detail.verify' | transloco }}
          </button>
        }
      </ui-page-header>

      <div class="grid">
        @if (c.futurePersonConflict) {
          <section class="card wide warn" role="alert" data-test="future-person-conflict">
            <h2>{{ 'questionnaire.detail.conflictTitle' | transloco }}</h2>
            <p>{{ 'questionnaire.detail.conflictText' | transloco }}</p>
          </section>
        }
        <section class="card wide">
          <h2>{{ 'questionnaire.detail.package' | transloco }}</h2>
          <dl>
            <dt>{{ 'questionnaire.sentAt' | transloco }}</dt><dd class="ui-mono">{{ c.status.sentAt | kyivDate: true }}</dd>
            @if (c.status.submittedAt) { <dt>{{ 'questionnaire.submittedAt' | transloco }}</dt><dd class="ui-mono">{{ c.status.submittedAt | kyivDate: true }}</dd> }
            @if (c.status.verifiedAt) { <dt>{{ 'questionnaire.verifiedAt' | transloco }}</dt><dd class="ui-mono">{{ c.status.verifiedAt | kyivDate: true }}</dd> }
            @if (c.status.transferredAt) { <dt>{{ 'questionnaire.transferredAt' | transloco }}</dt><dd class="ui-mono">{{ c.status.transferredAt | kyivDate: true }}</dd> }
            @if (c.futurePersonId) { <dt>{{ 'questionnaire.detail.futurePerson' | transloco }}</dt><dd class="ui-mono" data-test="future-person">{{ c.futurePersonId }}</dd> }
          </dl>
          @if (isVerified()) {
            <div class="row" *hasPermission="perms.questionnaireExport">
              <button uiButton type="button" [disabled]="busy()" (click)="export('xlsx')" data-test="export-xlsx"><ui-icon name="download" /> {{ 'questionnaire.detail.exportXlsx' | transloco }}</button>
              <button uiButton type="button" [disabled]="busy()" (click)="export('json')" data-test="export-json"><ui-icon name="download" /> {{ 'questionnaire.detail.exportJson' | transloco }}</button>
              @if (c.status.status === 'verified') {
                <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="markTransferred()" data-test="transferred">{{ 'questionnaire.detail.transferred' | transloco }}</button>
              }
            </div>
          } @else if (c.status.status === 'submitted') {
            <p class="ui-mute">{{ 'questionnaire.detail.verifyFirst' | transloco }}</p>
          } @else {
            <p class="ui-mute">{{ 'questionnaire.detail.notSubmitted' | transloco }}</p>
          }
        </section>

        @if (c.status.status !== 'sent' && c.status.status !== 'opened') {
          @for (s of sections(); track s.id) {
            <section class="card wide" [attr.data-test]="'section-' + s.id">
              <header>
                <h2>{{ s.title }}</h2>
                @if (s.securityOnly) { <span class="chip">{{ 'questionnaire.detail.securitySection' | transloco }}</span> }
                @if (canEdit() && editing() !== s.id) {
                  <button *hasPermission="perms.questionnaireVerify" uiButton size="sm" type="button" (click)="startEdit(s)" [attr.data-test]="'edit-' + s.id">
                    {{ 'questionnaire.detail.correct' | transloco }}
                  </button>
                }
              </header>
              @if (editing() === s.id && form(); as f) {
                <div class="form">
                  @for (field of s.fields; track field.key) {
                    <ui-questionnaire-field [field]="field" [control]="f.get(field.key)!" [group]="f" [path]="s.id + '.' + field.key"
                                            [errors]="errors()" [labels]="labels()" [class.wide]="field.type === 'textArea' || field.type === 'list'" />
                  }
                </div>
                <div class="row">
                  <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="saveEdit(s)" data-test="save-correction">{{ 'app.save' | transloco }}</button>
                  <button uiButton type="button" (click)="cancelEdit()">{{ 'app.cancel' | transloco }}</button>
                </div>
              } @else {
                <ui-questionnaire-view [section]="s" [data]="dataOf(s.id)" [corrections]="correctionPaths()" [labels]="labels()" />
              }
            </section>
          }
          <section class="card wide">
            <h2>{{ 'questionnaire.detail.documents' | transloco }}</h2>
            <app-questionnaire-documents [documents]="c.documents" />
          </section>
        } @else {
          <section class="card wide"><p class="ui-mute" data-test="not-submitted">{{ 'questionnaire.detail.notSubmitted' | transloco }}</p></section>
        }
      </div>
    }
  `,
  styles: `
    .grid { display: grid; grid-template-columns: 1fr; gap: 16px; max-width: 960px; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 12px; font-size: 13px; }
    header { display: flex; align-items: center; gap: 10px; }
    header h2 { flex: 1; }
    h2 { font-size: 14px; font-weight: 600; }
    dl { display: grid; grid-template-columns: 200px 1fr; gap: 6px 12px; margin: 0; }
    dt { color: var(--ui-mute); } dd { margin: 0; }
    .row { display: flex; gap: 8px; flex-wrap: wrap; }
    .chip { font-size: 11px; background: var(--ui-ai-2); color: var(--ui-ai); border-radius: 999px; padding: 1px 8px; }
    .form { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; }
    .form .wide { grid-column: 1 / -1; }
    .warn { border-color: var(--ui-warn); background: var(--ui-warn-2); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuestionnaireDetail implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(PortalService);
  private readonly templates = inject(QuestionnaireTemplates);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly content = signal<QuestionnaireContentDto | null>(null);
  private readonly template = signal<QuestionnaireTemplate | null>(null);
  protected readonly editing = signal<string | null>(null);
  protected readonly form = signal<SectionGroup | null>(null);
  protected readonly errors = signal<Record<string, string[]>>({});
  protected readonly busy = signal(false);

  /** Без дозволу СБ — ні розділу IV, ні полів securityOnly (відомості про судимість: кадровик бачить лише «так/ні»). */
  protected readonly sections = computed<QSection[]>(() => {
    const security = this.content()?.securitySectionIncluded === true;
    return sectionsOf(this.template())
      .filter((s) => s.fields.length > 0 && (!s.securityOnly || security))
      .map((s) => (security ? s : { ...s, fields: s.fields.filter((f) => !f.securityOnly) }));
  });
  protected readonly tone = computed(() => statusTone(this.content()?.status.status ?? ''));
  protected readonly isVerified = computed(() => ['verified', 'transferred_1c'].includes(this.content()?.status.status ?? ''));
  protected readonly canEdit = computed(() => this.content()?.status.status !== 'transferred_1c');
  protected readonly correctionPaths = computed(() => (this.content()?.corrections ?? []).map((c) => c.path));
  protected readonly labels = computed(() => {
    const t = (k: string) => this.i18n.translate(k);
    return {
      add: t('form.add'), remove: t('form.remove'), record: t('form.record'), choose: t('form.choose'),
      yes: t('app.yes'), no: t('app.no'), empty: t('form.empty'), corrected: t('questionnaire.detail.corrected'),
    };
  });

  ngOnInit(): void {
    this.reload();
  }

  protected dataOf(sectionId: string): unknown { return (this.content()?.data as Record<string, unknown> | undefined)?.[sectionId] ?? {}; }

  private reload(): void {
    this.api.getQuestionnaire({ id: this.id() }).subscribe((c) => {
      const version = Number(c.templateVersion);
      if (this.templateVersion !== version) {
        this.templateVersion = version;
        this.templates.get('staff', version).subscribe((t) => this.template.set(t));
      }
      this.content.set(c);
    });
  }

  private templateVersion?: number;

  private run<T>(call: Observable<T>, done: string, after: (r: T) => void = () => this.reload()): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: (r) => { this.busy.set(false); this.toast.success(this.i18n.translate(done)); after(r); },
      error: () => this.busy.set(false),
    });
  }

  protected verify(): void { this.run(this.api.verifyQuestionnaire({ id: this.id() }), 'questionnaire.detail.verified'); }
  protected markTransferred(): void { this.run(this.api.markQuestionnaireTransferred({ id: this.id() }), 'questionnaire.detail.transferredDone'); }

  protected export(format: 'xlsx' | 'json'): void {
    this.run(this.api.exportQuestionnaire({ id: this.id(), format }), 'questionnaire.detail.exported',
      (body) => saveBlob(body, `questionnaire-${this.id()}.${format}`));
  }

  protected startEdit(s: QSection): void {
    this.errors.set({});
    this.form.set(buildGroup(s.fields, this.dataOf(s.id)));
    this.editing.set(s.id);
  }

  protected cancelEdit(): void { this.editing.set(null); this.form.set(null); this.errors.set({}); }

  protected saveEdit(s: QSection): void {
    const form = this.form();
    if (!form || this.busy()) return;
    this.busy.set(true);
    this.api.correctQuestionnaireSection({ id: this.id(), sectionId: s.id, body: { data: toPayload(s.fields, form) } }).subscribe({
      next: (c) => { this.busy.set(false); this.content.set(c); this.cancelEdit(); this.toast.success(this.i18n.translate('questionnaire.detail.correctedSaved')); },
      error: (e) => { this.busy.set(false); this.errors.set(fieldErrors(e)); },
    });
  }
}
