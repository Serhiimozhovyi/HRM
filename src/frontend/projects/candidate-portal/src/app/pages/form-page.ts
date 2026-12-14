import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PublicDocumentDto, PublicQuestionnaireDto, PublicQuestionnaireService, QuestionnaireTemplate } from 'portal-api';
import {
  QSection, QuestionnaireLabels, SectionGroup, UiQuestionnaireField, buildGroup, isDocumentRequired, missingRequired, toPayload,
} from 'questionnaire';
import { debounceTime, firstValueFrom, map, switchMap } from 'rxjs';
import { UiButton, UiDialog, UiIcon } from 'ui';
import { problemOf } from '../core/problem';
import { DocumentsStep } from './documents-step';
import { PageShell } from './page-shell';

type State = 'loading' | 'ready' | 'expired' | 'error';
type SaveState = 'idle' | 'saving' | 'saved' | 'error';

interface Problem { sectionId: string; title: string; messages: string[]; }

const AUTOSAVE_MS = 1200;
const DOCUMENTS = 'documents';

/**
 * Анкета: кроки-розділи за шаблоном з бекенду, автозбереження розділу після паузи, завантаження документів, надсилання.
 * Валідує бекенд (той самий шаблон): його помилки по полях показуються біля полів і зведено перед кнопкою надсилання.
 */
@Component({
  selector: 'portal-form-page',
  imports: [TranslocoPipe, UiButton, UiDialog, UiIcon, UiQuestionnaireField, DocumentsStep, PageShell],
  template: `
    <portal-page-shell [brand]="'app.name' | transloco" [wide]="true">
      @if (state() === 'ready') {
        <button portalTop uiButton variant="ghost" size="sm" type="button" (click)="logout()" data-test="logout">
          <ui-icon name="log-out" /> {{ 'form.logout' | transloco }}
        </button>
      }

      @switch (state()) {
        @case ('loading') { <p class="note" data-test="loading">{{ 'app.loading' | transloco }}</p> }
        @case ('expired') {
          <section class="card narrow" data-test="expired">
            <h1>{{ 'form.expiredTitle' | transloco }}</h1>
            <p>{{ 'form.expired' | transloco }}</p>
          </section>
        }
        @case ('error') {
          <section class="card narrow" data-test="load-error">
            <h1>{{ 'errors.generic' | transloco }}</h1>
            <p>{{ 'form.loadError' | transloco }}</p>
            <button uiButton type="button" (click)="load()">{{ 'form.retry' | transloco }}</button>
          </section>
        }
        @case ('ready') {
          @if (!editable()) {
            <section class="card narrow" data-test="done">
              <h1>{{ 'form.done.title' | transloco }}</h1>
              <p>{{ 'form.done.' + (q()?.status ?? 'submitted') | transloco }}</p>
              <p class="note">{{ 'form.done.hint' | transloco }}</p>
            </section>
          } @else {
            <div class="layout">
              <nav class="steps" [attr.aria-label]="'form.steps' | transloco">
                <ol>
                  @for (s of sections(); track s.id; let i = $index) {
                    <li>
                      <button type="button" class="step" [class.current]="i === step()" [class.done]="isDone(s)"
                              [attr.aria-current]="i === step() ? 'step' : null" (click)="go(i)" [attr.data-test]="'step-' + s.id">
                        <span class="num">@if (isDone(s)) { <ui-icon name="check" [size]="14" /> } @else { {{ i + 1 }} }</span>
                        <span class="label">{{ s.title }}</span>
                        @if (sectionErrors(s.id) > 0) { <span class="bad" [attr.aria-label]="'form.hasErrors' | transloco">!</span> }
                      </button>
                    </li>
                  }
                </ol>
              </nav>

              @if (current(); as s) {
                <section class="card panel" [attr.data-test]="'section-' + s.id">
                  <header>
                    <p class="progress">{{ 'form.step' | transloco: { n: step() + 1, total: sections().length } }}</p>
                    <h1>{{ s.title }}</h1>
                    @if (s.description) { <p class="desc">{{ s.description }}</p> }
                    <p class="save" role="status" data-test="save-state" [class.err]="saveState() === 'error'">
                      @switch (saveState()) {
                        @case ('saving') { {{ 'form.saving' | transloco }} }
                        @case ('saved') { {{ 'form.saved' | transloco: { time: savedTime() } }} }
                        @case ('error') { {{ 'form.saveError' | transloco }} }
                      }
                    </p>
                  </header>

                  @if (problems().length > 0 && showProblems()) {
                    <div class="problems" role="alert" data-test="problems">
                      <strong>{{ 'form.problems' | transloco }}</strong>
                      <ul>
                        @for (p of problems(); track p.sectionId) {
                          <li><button type="button" class="link" (click)="goTo(p.sectionId)">{{ p.title }}</button>: {{ p.messages[0] }}@if (p.messages.length > 1) { (+{{ p.messages.length - 1 }}) }</li>
                        }
                      </ul>
                    </div>
                  }

                  @if (s.id === documentsId) {
                    <portal-documents-step [kinds]="s.documents ?? []" [documents]="documents()" [requiredKinds]="requiredKinds()"
                                           [errors]="documentErrors()" (uploaded)="onUploaded($event)" (deleted)="onDeleted($event)" />
                  } @else {
                    <div class="grid">
                      @for (f of s.fields; track f.key) {
                        <ui-questionnaire-field [field]="f" [control]="forms[s.id].get(f.key)!" [group]="forms[s.id]"
                                                [path]="s.id + '.' + f.key" [errors]="errors()" [labels]="labels"
                                                [class.wide]="f.type === 'textArea' || f.type === 'list' || f.type === 'checkbox'" />
                      }
                    </div>
                  }

                  <footer>
                    <button uiButton type="button" [disabled]="step() === 0" (click)="back()" data-test="back">{{ 'app.back' | transloco }}</button>
                    @if (isLast()) {
                      <button uiButton variant="primary" type="button" [disabled]="submitting()" (click)="confirming.set(true)" data-test="submit">
                        {{ 'form.submit' | transloco }}
                      </button>
                    } @else {
                      <button uiButton variant="primary" type="button" (click)="next()" data-test="next">{{ 'form.next' | transloco }}</button>
                    }
                  </footer>
                </section>
              }
            </div>
          }
        }
      }

      @if (confirming()) {
        <ui-dialog [title]="'form.confirm.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="confirming.set(false)">
          <p>{{ 'form.confirm.text' | transloco }}</p>
          <ng-container uiDialogActions>
            <button uiButton type="button" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
            <button uiButton variant="primary" type="button" [disabled]="submitting()" (click)="submit()" data-test="confirm-submit">
              {{ 'form.confirm.yes' | transloco }}
            </button>
          </ng-container>
        </ui-dialog>
      }
    </portal-page-shell>
  `,
  styles: `
    .note { color: var(--ui-mute); font-size: 13px; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 24px; }
    .narrow { max-width: 520px; margin: 0 auto; display: flex; flex-direction: column; gap: 12px; }
    h1 { font-size: 18px; letter-spacing: -0.01em; }
    .layout { display: grid; grid-template-columns: 240px minmax(0, 1fr); gap: 20px; align-items: start; }
    .steps { position: sticky; top: 16px; }
    .steps ol { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
    .step { width: 100%; display: flex; align-items: center; gap: 10px; text-align: left; border: 0; background: transparent; padding: 8px 10px; border-radius: 8px; cursor: pointer; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); }
    .step:hover { background: var(--ui-bg); }
    .step.current { background: var(--ui-acc-2); color: var(--ui-acc); }
    .num { flex: none; width: 24px; height: 24px; border-radius: 50%; display: grid; place-items: center; font-size: 12px; background: var(--ui-bg-3); color: var(--ui-ink-2); }
    .step.done .num { background: var(--ui-ok-2); color: var(--ui-ok); }
    .step.current .num { background: var(--ui-acc); color: #fff; }
    .label { flex: 1; min-width: 0; }
    .bad { color: var(--ui-bad); font-weight: 700; }
    .panel { display: flex; flex-direction: column; gap: 16px; }
    .progress { font-size: 12px; color: var(--ui-mute); }
    .desc { color: var(--ui-ink-2); font-size: 13px; margin-top: 4px; }
    .save { font-size: 12px; color: var(--ui-mute); min-height: 18px; margin-top: 4px; }
    .save.err { color: var(--ui-bad); }
    .problems { background: var(--ui-bad-2); border: 1px solid var(--ui-bad); border-radius: var(--ui-r); padding: 10px 14px; font-size: 13px; color: var(--ui-ink); }
    .problems ul { margin: 6px 0 0; padding-left: 18px; }
    .link { border: 0; background: none; padding: 0; color: var(--ui-acc); cursor: pointer; font: inherit; text-decoration: underline; }
    .grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; }
    .grid .wide { grid-column: 1 / -1; }
    footer { display: flex; justify-content: space-between; gap: 8px; padding-top: 8px; border-top: 1px solid var(--ui-line); }
    @media (max-width: 820px) {
      .layout { grid-template-columns: minmax(0, 1fr); gap: 12px; }
      .steps { position: static; overflow-x: auto; margin: 0 -12px; padding: 0 12px; }
      .steps ol { flex-direction: row; gap: 6px; }
      .step { width: auto; padding: 6px 8px; background: var(--ui-bg); border: 1px solid var(--ui-line); }
      .step:not(.current) .label { display: none; }
      .card { padding: 16px; }
      .grid { grid-template-columns: minmax(0, 1fr); }
      footer { position: sticky; bottom: 0; background: var(--ui-bg); margin: 0 -16px -16px; padding: 12px 16px; }
      footer .ui-btn { flex: 1; }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FormPage implements OnInit {
  private readonly api = inject(PublicQuestionnaireService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly documentsId = DOCUMENTS;
  protected readonly state = signal<State>('loading');
  protected readonly template = signal<QuestionnaireTemplate | null>(null);
  protected readonly q = signal<PublicQuestionnaireDto | null>(null);
  protected readonly documents = signal<PublicDocumentDto[]>([]);
  protected readonly step = signal(0);
  protected readonly errors = signal<Record<string, string[]>>({});
  protected readonly saveState = signal<SaveState>('idle');
  protected readonly savedAt = signal<Date | null>(null);
  protected readonly confirming = signal(false);
  protected readonly submitting = signal(false);
  protected readonly showProblems = signal(false);
  /** Лічильник змін форм: оновлює позначки кроків і обов'язковість документів. */
  private readonly rev = signal(0);

  protected forms: Record<string, SectionGroup> = {};
  protected labels!: QuestionnaireLabels;

  private readonly dirty = new Set<string>();
  private chain: Promise<unknown> = Promise.resolve();

  protected readonly sections = computed<QSection[]>(() => (this.template()?.sections ?? []) as QSection[]);
  protected readonly current = computed(() => this.sections()[this.step()] ?? null);
  protected readonly editable = computed(() => this.q()?.editable ?? false);
  protected readonly isLast = computed(() => this.step() === this.sections().length - 1);
  protected readonly savedTime = computed(() => {
    const d = this.savedAt();
    return d ? d.toLocaleTimeString('uk-UA', { timeZone: 'Europe/Kyiv', hour: '2-digit', minute: '2-digit' }) : '';
  });

  protected readonly requiredKinds = computed(() => {
    this.rev();
    const docs = this.sections().find((s) => s.id === DOCUMENTS);
    return (docs?.documents ?? []).filter((k) => isDocumentRequired(k, this.forms, DOCUMENTS)).map((k) => k.code);
  });

  protected readonly documentErrors = computed(() => {
    const out: Record<string, string> = {};
    for (const [path, messages] of Object.entries(this.errors()))
      if (path.startsWith(`${DOCUMENTS}.`) && messages[0]) out[path.slice(DOCUMENTS.length + 1)] = messages[0];
    return out;
  });

  protected readonly problems = computed<Problem[]>(() => {
    const bySection = new Map<string, string[]>();
    for (const [path, messages] of Object.entries(this.errors())) {
      const id = path.split(/[.[]/)[0];
      bySection.set(id, [...(bySection.get(id) ?? []), ...messages]);
    }
    return this.sections().filter((s) => bySection.has(s.id)).map((s) => ({ sectionId: s.id, title: s.title, messages: bySection.get(s.id)! }));
  });

  ngOnInit(): void {
    const t = (k: string) => this.i18n.translate(k);
    this.labels = {
      add: t('form.labels.add'), remove: t('form.labels.remove'), record: t('form.labels.record'), choose: t('form.labels.choose'),
      yes: t('app.yes'), no: t('app.no'), empty: '', corrected: '',
    };
    this.load();
  }

  protected load(): void {
    this.state.set('loading');
    // Шаблон — тієї версії, за якою видано анкету (v1 лишається v1).
    this.api.getPublicQuestionnaire().pipe(
      switchMap((q) => this.api.getQuestionnaireTemplate({ version: q.templateVersion }).pipe(map((template) => ({ template, q })))),
    ).subscribe({
      next: ({ template, q }) => {
        this.template.set(template);
        this.q.set(q);
        this.documents.set(q.documents);
        this.buildForms(template, q.data);
        this.state.set('ready');
      },
      error: (e) => this.state.set([401, 404].includes(problemOf(e).status) ? 'expired' : 'error'),
    });
  }

  private buildForms(template: QuestionnaireTemplate, data: unknown): void {
    const all = (data ?? {}) as Record<string, unknown>;
    this.forms = {};
    for (const s of template.sections as QSection[]) {
      if (s.fields.length === 0) continue;
      const group = buildGroup(s.fields, all[s.id]);
      this.forms[s.id] = group;
      group.valueChanges.pipe(
        takeUntilDestroyed(this.destroyRef),
      ).subscribe(() => { this.dirty.add(s.id); this.rev.update((n) => n + 1); });
      group.valueChanges.pipe(debounceTime(AUTOSAVE_MS), takeUntilDestroyed(this.destroyRef)).subscribe(() => void this.enqueue(s.id));
    }
    this.rev.update((n) => n + 1);
  }

  // ---- Збереження ----

  /** Зберігає розділ у порядку черги; нічого не робить, якщо розділ уже збережено. */
  private enqueue(id: string): Promise<boolean> {
    const next = this.chain.then(() => (this.dirty.has(id) ? this.persist(id) : true));
    this.chain = next.catch(() => undefined);
    return next as Promise<boolean>;
  }

  private async persist(id: string): Promise<boolean> {
    const section = this.sections().find((s) => s.id === id);
    const form = this.forms[id];
    if (!section || !form) return true;
    this.dirty.delete(id);
    this.saveState.set('saving');
    try {
      await firstValueFrom(this.api.saveQuestionnaireSection({ sectionId: id, body: { data: toPayload(section.fields, form) } }));
      this.clearErrors(id);
      this.saveState.set('saved');
      this.savedAt.set(new Date());
      return true;
    } catch (e) {
      this.dirty.add(id);
      const p = problemOf(e);
      if (p.status === 401) this.state.set('expired');
      else {
        this.saveState.set('error');
        if (Object.keys(p.errors).length > 0) this.mergeErrors(id, p.errors);
      }
      return false;
    }
  }

  /** Дочекатися всіх незбережених розділів. true — усе збережено. */
  protected async flush(): Promise<boolean> {
    const results = await Promise.all([...this.dirty].map((id) => this.enqueue(id)));
    await this.chain;
    return results.every(Boolean);
  }

  private clearErrors(id: string): void {
    this.errors.update((all) => Object.fromEntries(Object.entries(all).filter(([path]) => !path.startsWith(`${id}.`))));
  }

  private mergeErrors(id: string, incoming: Record<string, string[]>): void {
    this.errors.update((all) => ({ ...Object.fromEntries(Object.entries(all).filter(([path]) => !path.startsWith(`${id}.`))), ...incoming }));
  }

  // ---- Навігація й позначки ----

  protected isDone(s: QSection): boolean {
    this.rev();
    if (s.id === DOCUMENTS) {
      const kinds = new Set(this.documents().map((d) => d.kind));
      return (s.documents ?? []).every((k) => !this.requiredKinds().includes(k.code) || kinds.has(k.code));
    }
    const form = this.forms[s.id];
    return !!form && missingRequired(s.fields, form) === 0 && this.sectionErrors(s.id) === 0 && this.hasAnyValue(s);
  }

  private hasAnyValue(s: QSection): boolean {
    return s.fields.some((f) => f.required || f.requiredWhen) || Object.keys(toPayload(s.fields, this.forms[s.id])).length > 0;
  }

  protected sectionErrors(id: string): number {
    return Object.keys(this.errors()).filter((path) => path.startsWith(`${id}.`)).length;
  }

  protected async go(index: number): Promise<void> {
    await this.flush();
    this.step.set(index);
    window.scrollTo?.({ top: 0 });
  }

  protected goTo(sectionId: string): void {
    void this.go(Math.max(0, this.sections().findIndex((s) => s.id === sectionId)));
  }

  protected back(): void { void this.go(Math.max(0, this.step() - 1)); }

  protected async next(): Promise<void> {
    if (await this.flush()) await this.go(Math.min(this.sections().length - 1, this.step() + 1));
  }

  // ---- Документи ----

  protected onUploaded(doc: PublicDocumentDto): void {
    this.documents.update((list) => [...list, doc]);
    this.errors.update((all) => Object.fromEntries(Object.entries(all).filter(([path]) => path !== `${DOCUMENTS}.${doc.kind}`)));
  }

  protected onDeleted(fileId: string): void { this.documents.update((list) => list.filter((d) => d.fileId !== fileId)); }

  // ---- Надсилання й вихід ----

  protected async submit(): Promise<void> {
    if (this.submitting()) return;
    this.submitting.set(true);
    this.showProblems.set(false);
    try {
      if (!(await this.flush())) return this.reject();
      const result = await firstValueFrom(this.api.submitQuestionnaire());
      this.q.update((q) => (q ? { ...q, editable: false, status: result.status } : q));
      this.confirming.set(false);
    } catch (e) {
      const p = problemOf(e);
      if (p.status === 401) this.state.set('expired');
      else if (p.code === 'questionnaire_locked') this.load();
      else if (Object.keys(p.errors).length > 0) {
        this.errors.set(p.errors);
        this.reject();
      } else this.saveState.set('error');
    } finally {
      this.submitting.set(false);
      this.confirming.set(false);
    }
  }

  /** Є помилки полів: закрити діалог, показати зведення й перейти до першого розділу з помилкою. */
  private reject(): void {
    this.confirming.set(false);
    this.showProblems.set(true);
    const first = this.problems()[0];
    if (first) this.goTo(first.sectionId);
  }

  protected logout(): void {
    this.api.closeQuestionnaireSession().subscribe({ complete: () => void this.router.navigateByUrl('/bye'), error: () => void this.router.navigateByUrl('/bye') });
  }
}
