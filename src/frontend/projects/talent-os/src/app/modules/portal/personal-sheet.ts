import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PersonalSheetDto, PortalService, QuestionnaireTemplate } from 'api';
import { QField, QSection, UiQuestionnaireView } from 'questionnaire';
import { UiButton, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { QuestionnaireTemplates, sectionsOf } from './questionnaire-common';

/** Лише поля з ознакою personalSheet; поля й розділи securityOnly — ніколи (межа — бекенд, тут лише відображення). */
export function personalSheetSections(sections: QSection[]): QSection[] {
  const keep = (fields: QField[]): QField[] => fields
    .filter((f) => f.personalSheet && !f.securityOnly)
    .map((f) => (f.items ? { ...f, items: keep(f.items) } : f));
  return sections
    .filter((s) => !s.securityOnly)
    .map((s) => ({ ...s, description: null, fields: keep(s.fields) }))
    .filter((s) => s.fields.length > 0);
}

/**
 * «Особовий листок» для кадровика (TDD questionnaire-fields-v2, PR 2): проєкція анкети з бекенду — без складу родини
 * (лише сімейний стан, Q-307) і розділу IV; підпис із версіями текстів ознайомлень і повідомлення про наслідки.
 */
@Component({
  selector: 'app-personal-sheet',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiQuestionnaireView, KyivDatePipe],
  template: `
    @if (sheet(); as s) {
      <ui-page-header [title]="'questionnaire.sheet.title' | transloco" [crumbs]="'questionnaire.list.title' | transloco"
                      [subtitle]="'questionnaire.sheet.subtitle' | transloco">
        <a uiButton [routerLink]="['..']" data-test="to-questionnaire">{{ 'questionnaire.sheet.back' | transloco }}</a>
      </ui-page-header>
      <div class="grid">
        @for (section of sections(); track section.id) {
          <section class="card" [attr.data-test]="'sheet-' + section.id">
            <h2>{{ section.title }}</h2>
            <ui-questionnaire-view [section]="section" [data]="dataOf(section.id)" [corrections]="[]" [labels]="labels()" />
          </section>
        }
        <section class="card" data-test="sheet-signature">
          <h2>{{ 'questionnaire.sheet.signature' | transloco }}</h2>
          @if (s.consent; as c) {
            <dl>
              <dt>{{ 'questionnaire.sheet.signedAt' | transloco }}</dt><dd class="ui-mono">{{ c.signedAt | kyivDate: true }}</dd>
              @if (c.noticeVersion) { <dt>{{ 'questionnaire.sheet.noticeVersion' | transloco }}</dt><dd class="ui-mono">{{ c.noticeVersion }}</dd> }
              @if (c.ackPersonalDataVersion) { <dt>{{ 'questionnaire.sheet.ackPersonalDataVersion' | transloco }}</dt><dd class="ui-mono">{{ c.ackPersonalDataVersion }}</dd> }
              @if (c.ackInternalRulesVersion) { <dt>{{ 'questionnaire.sheet.ackInternalRulesVersion' | transloco }}</dt><dd class="ui-mono">{{ c.ackInternalRulesVersion }}</dd> }
            </dl>
          } @else {
            <p class="ui-mute">{{ 'questionnaire.sheet.noSignature' | transloco }}</p>
          }
        </section>
      </div>
    }
  `,
  styles: `
    .grid { display: grid; grid-template-columns: 1fr; gap: 16px; max-width: 960px; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 12px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; }
    dl { display: grid; grid-template-columns: 320px 1fr; gap: 6px 12px; margin: 0; }
    dt { color: var(--ui-mute); } dd { margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PersonalSheet implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(PortalService);
  private readonly templates = inject(QuestionnaireTemplates);
  private readonly i18n = inject(TranslocoService);

  protected readonly sheet = signal<PersonalSheetDto | null>(null);
  private readonly template = signal<QuestionnaireTemplate | null>(null);
  protected readonly sections = computed(() => personalSheetSections(sectionsOf(this.template())));
  protected readonly labels = computed(() => {
    const t = (k: string) => this.i18n.translate(k);
    return {
      add: t('form.add'), remove: t('form.remove'), record: t('form.record'), choose: t('form.choose'),
      yes: t('app.yes'), no: t('app.no'), empty: t('form.empty'), corrected: t('questionnaire.detail.corrected'),
    };
  });

  ngOnInit(): void {
    this.api.getQuestionnairePersonalSheet({ id: this.id() }).subscribe((s) => {
      this.templates.get('staff', Number(s.templateVersion)).subscribe((t) => this.template.set(t));
      this.sheet.set(s);
    });
  }

  protected dataOf(sectionId: string): unknown { return (this.sheet()?.data as Record<string, unknown> | undefined)?.[sectionId] ?? {}; }
}
