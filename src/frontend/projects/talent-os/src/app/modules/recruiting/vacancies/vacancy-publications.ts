import { HttpContext } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { JobBoardDto, PublicationDto, RecruitingService } from 'api';
import { Observable, filter, timer } from 'rxjs';
import { UiBadgeTone, UiButton, UiDateInput, UiDialog, UiFormField, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { PERMISSIONS } from '../../../core/permissions';
import { kyivDay } from '../interviews/interview-time';

const TONES: Record<string, UiBadgeTone> = { manual: 'neutral', queued: 'accent', published: 'ok', closing: 'accent', closed: 'neutral', failed: 'bad' };
export const PUBLICATION_POLL_MS = 10_000;

/**
 * Вкладка «Публікації»: на підключені сайти HRM публікує сама, для решти рекрутер копіює текст і вносить посилання.
 * Коли автопублікацію вимкнено тоглом, лишається тільки ручний шлях.
 */
@Component({
  selector: 'app-vacancy-publications',
  imports: [ReactiveFormsModule, TranslocoPipe, KyivDatePipe, UiButton, UiDateInput, UiDialog, UiFormField, UiIcon, UiStatusBadge],
  template: `
    <section class="pubs">
      <div class="card">
        <h2>{{ 'publications.text' | transloco }}</h2>
        @if (canPublish()) {
          <textarea rows="14" maxlength="20000" [formControl]="text" [attr.aria-label]="'publications.text' | transloco" data-test="pub-edit"></textarea>
          <fieldset data-test="pub-sites">
            <legend>{{ 'publications.where' | transloco }}</legend>
            @for (b of connected(); track b.code) {
              <label [class.ui-mute]="taken().has(b.code)">
                <input type="checkbox" [checked]="picked().has(b.code)" [disabled]="taken().has(b.code)" (change)="toggle(b.code)" [attr.data-test]="'site-' + b.code" />
                {{ b.name }}@if (taken().has(b.code)) { <span>({{ 'publications.already' | transloco }})</span> }
              </label>
            }
          </fieldset>
          @if (manualSites(); as names) { <p class="ui-mute" data-test="pub-manual-sites">{{ 'publications.manualSites' | transloco: { names } }}</p> }
          <div class="row">
            <button uiButton variant="primary" type="button" [disabled]="busy() || picked().size === 0 || !advert().trim()" (click)="publish()" data-test="publish">{{ 'publications.publish' | transloco }}</button>
            <button uiButton type="button" (click)="copy(advert())" data-test="copy-text"><ui-icon name="copy" /> {{ 'publications.copy' | transloco }}</button>
          </div>
        } @else if (advert()) {
          <pre data-test="pub-text">{{ advert() }}</pre>
          <button uiButton type="button" (click)="copy(advert())" data-test="copy-text"><ui-icon name="copy" /> {{ 'publications.copy' | transloco }}</button>
        }
      </div>
      <div class="card">
        <h2>{{ 'publications.list' | transloco }}</h2>
        @if (publications().length === 0) { <p class="ui-mute">{{ 'publications.empty' | transloco }}</p> }
        <ul>
          @for (p of publications(); track p.id) {
            <li [attr.data-test]="'pub-' + p.id">
              <div class="row">
                <strong>{{ p.site }}</strong>
                @if (p.siteCode) { <ui-status-badge [tone]="tone(p)">{{ statusKey(p) | transloco }}</ui-status-badge> }
                <span class="ui-mute ui-mono">{{ p.publishedOn | kyivDate }}</span>
                <span class="ui-mute">{{ p.byName ?? ('publications.auto' | transloco) }}</span>
              </div>
              @if (p.url && p.status !== 'closed') { <a [href]="p.url" target="_blank" rel="noopener noreferrer">{{ p.url }}</a> }
              @if (p.error) { <span [class.bad]="p.status === 'failed'" [class.ui-mute]="p.status !== 'failed'" data-test="pub-error">{{ p.error }}</span> }
              @if (boards() && canWrite && p.siteCode) {
                @if (p.status === 'failed' && !p.url) { <span class="ui-mute">{{ 'publications.fixHint' | transloco }}</span> }
                <div class="row">
                  @if (p.status === 'failed') { <button uiButton size="sm" type="button" [disabled]="busy()" (click)="retry(p)" data-test="pub-retry">{{ 'publications.retry' | transloco }}</button> }
                  @if (p.status === 'published') { <button uiButton size="sm" type="button" [disabled]="busy()" (click)="closing.set(p)" data-test="pub-close">{{ 'publications.close' | transloco }}</button> }
                  @if (p.status === 'queued' || (p.status === 'failed' && !p.url)) { <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy()" (click)="close(p)" data-test="pub-drop">{{ 'publications.drop' | transloco }}</button> }
                </div>
              }
            </li>
          }
        </ul>
        @if (canWrite) {
          <form [formGroup]="pubForm" (ngSubmit)="add()" novalidate>
            <h3>{{ 'publications.manualTitle' | transloco }}</h3>
            <ui-form-field #s [label]="'publications.site' | transloco" [required]="true"><input [id]="s.controlId" formControlName="site" data-test="pub-site" /></ui-form-field>
            <ui-form-field #u [label]="'publications.url' | transloco" [required]="true"><input [id]="u.controlId" formControlName="url" type="url" data-test="pub-url" /></ui-form-field>
            <ui-form-field #dt [label]="'publications.date' | transloco" [required]="true"><ui-date-input [inputId]="dt.controlId" formControlName="publishedOn" /></ui-form-field>
            <button uiButton type="submit" [disabled]="pubForm.invalid || busy()" data-test="pub-add">{{ 'publications.add' | transloco }}</button>
          </form>
        }
      </div>
    </section>
    @if (closing(); as p) {
      <ui-dialog [title]="'publications.closeTitle' | transloco" (closed)="closing.set(null)">
        <p>{{ 'publications.closeText' | transloco: { site: p.site } }}</p>
        <div uiDialogActions class="row">
          <button uiButton variant="ghost" type="button" (click)="closing.set(null)">{{ 'app.back' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="close(p)" data-test="pub-close-confirm">{{ 'publications.close' | transloco }}</button>
        </div>
      </ui-dialog>
    }
  `,
  styles: `
    .pubs { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; min-width: 0; }
    h2 { font-size: 14px; font-weight: 600; } h3 { font-size: 13px; font-weight: 600; margin: 0; }
    pre { white-space: pre-wrap; font: 12px/1.5 var(--ui-sans); margin: 0; background: var(--ui-bg-2); padding: 10px; border-radius: var(--ui-r); }
    textarea { font: 13px/1.5 var(--ui-sans); width: 100%; box-sizing: border-box; }
    fieldset { border: 0; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: 6px 16px; font-size: 13px; } legend { font-weight: 500; margin-bottom: 6px; padding: 0; }
    label { display: inline-flex; gap: 6px; align-items: center; }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; font-size: 13px; }
    li { display: flex; flex-direction: column; gap: 4px; padding: 8px 0; border-top: 1px solid var(--ui-line); overflow-wrap: anywhere; } li:first-child { border-top: 0; }
    .row { display: flex; gap: 8px 10px; flex-wrap: wrap; align-items: center; }
    .bad { color: var(--ui-bad); }
    form { display: flex; flex-direction: column; gap: 10px; border-top: 1px solid var(--ui-line); padding-top: 12px; }
    button[uiButton] { align-self: flex-start; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VacancyPublications implements OnInit {
  readonly vacancyId = input.required<string>();
  readonly open = input(true);
  readonly publications = input.required<readonly PublicationDto[]>();
  /** Перелік змінився на сервері: сторінка перечитує вакансію. */
  readonly changed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly canWrite = inject(AuthService).hasPermission(PERMISSIONS.publicationWrite);

  protected readonly text = new FormControl('', { nonNullable: true });
  protected readonly advert = toSignal(this.text.valueChanges, { initialValue: '' });
  /** null — автопублікацію вимкнено або перелік не прочитано: працює лише ручний шлях. */
  protected readonly boards = signal<readonly JobBoardDto[] | null>(null);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly busy = signal(false);
  protected readonly closing = signal<PublicationDto | null>(null);
  protected readonly connected = computed(() => (this.boards() ?? []).filter((b) => b.connected));
  protected readonly manualSites = computed(() => (this.boards() ?? []).filter((b) => !b.connected).map((b) => b.name).join(', '));
  protected readonly canPublish = computed(() => this.canWrite && this.open() && this.connected().length > 0);
  /** Сайти, де оголошення цієї вакансії вже є: друге поруч сервер не прийме. */
  protected readonly taken = computed(() => new Set(this.publications().filter((p) => p.siteCode && p.status !== 'closed').map((p) => p.siteCode!)));

  protected readonly pubForm = new FormGroup({
    site: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    url: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    publishedOn: new FormControl(kyivDay(new Date()), { nonNullable: true, validators: [Validators.required] }),
  });

  protected readonly tone = (p: PublicationDto): UiBadgeTone => TONES[p.status] ?? 'neutral';
  /** Невдале зняття (посилання вже є) і невдала публікація — різні проблеми для рекрутера. */
  protected readonly statusKey = (p: PublicationDto): string => 'publications.status.' + (p.status === 'failed' && p.url ? 'closeFailed' : p.status);

  ngOnInit(): void {
    this.api.getPublicationText({ id: this.vacancyId() }).subscribe((t) => { if (!this.text.dirty) this.text.setValue(t.text); });
    if (this.canWrite) this.api.listJobBoards(undefined, new HttpContext().set(SILENT_ERRORS, true)).subscribe({ next: (b) => this.boards.set(b), error: () => this.boards.set(null) });
    timer(PUBLICATION_POLL_MS, PUBLICATION_POLL_MS)
      .pipe(filter(() => this.publications().some((p) => p.status === 'queued' || p.status === 'closing')), takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.changed.emit());
  }

  protected toggle(code: string): void {
    this.picked.update((s) => { const n = new Set(s); if (!n.delete(code)) n.add(code); return n; });
  }

  protected publish(): void {
    this.run(this.api.publishVacancy({ id: this.vacancyId(), body: { sites: [...this.picked()], text: this.text.value.trim() } }), 'publications.sent', () => this.picked.set(new Set()));
  }
  protected retry(p: PublicationDto): void { this.run(this.api.retryPublication({ id: this.vacancyId(), publicationId: p.id }), 'publications.sent'); }
  protected close(p: PublicationDto): void { this.run(this.api.closePublication({ id: this.vacancyId(), publicationId: p.id }), p.url ? 'publications.closing' : 'publications.dropped'); }

  protected add(): void {
    if (this.pubForm.invalid) return;
    const v = this.pubForm.getRawValue();
    this.run(this.api.addPublication({ id: this.vacancyId(), body: { site: v.site.trim(), url: v.url.trim(), publishedOn: v.publishedOn } }), 'publications.added',
      () => this.pubForm.patchValue({ site: '', url: '' }));
  }

  protected copy(text: string): void {
    navigator.clipboard.writeText(text).then(
      () => this.toast.success(this.i18n.translate('publications.copied')),
      () => this.toast.error(this.i18n.translate('publications.copyFailed')),
    );
  }

  private run(call: Observable<unknown>, message: string, done?: () => void): void {
    if (this.busy()) return;
    this.busy.set(true);
    const settle = () => { this.busy.set(false); this.closing.set(null); this.changed.emit(); };
    call.subscribe({
      next: () => { done?.(); settle(); this.toast.success(this.i18n.translate(message)); },
      error: settle,
    });
  }
}
