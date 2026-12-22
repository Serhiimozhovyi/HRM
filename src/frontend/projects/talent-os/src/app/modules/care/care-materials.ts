import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychologyService, PublishedMaterialDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { PSYCH_STYLES, fileProblem, isUnavailable, quiet, saveFile } from '../psych/psych-common';
import { PsychFeatures } from '../psych/psych-features';
import { PsychUnavailable } from '../psych/psych-unavailable';

/**
 * «Підтримка» → «Матеріали» (БВ-16): опубліковані рекомендації, вправи й пам'ятки. Хто що читав, не фіксується.
 * Тому фільтри й відкритий матеріал НЕ в адресі (на відміну від робочих списків з `listState`): тема на кшталт «вигорання» в історії
 * браузера чи журналі проксі сама розповіла б про людину. Фільтрування лише в браузері, повний список приходить одним запитом.
 */
@Component({
  selector: 'app-care-materials',
  imports: [TranslocoPipe, RouterLink, UiPageHeader, UiButton, UiFormField, UiStatusBadge, UiEmptyState, PsychUnavailable],
  template: `
    <ui-page-header [title]="'care.materials.title' | transloco" [subtitle]="'care.materials.subtitle' | transloco">
      @if (features.selfBookingOn()) { <a uiButton routerLink="/care">{{ 'care.bookings.book' | transloco }}</a> }
    </ui-page-header>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (off()) {
      <ui-empty-state icon="info" [title]="'care.materials.off' | transloco" data-test="materials-off" />
    } @else {
      <p class="notice" data-test="privacy-note">{{ 'care.materials.privacy' | transloco }}</p>
      @if (loading()) {
        <p class="ui-mute">{{ 'app.loading' | transloco }}</p>
      } @else if (failed()) {
        <p role="alert" data-test="materials-failed">{{ 'care.materials.failed' | transloco }}
          <button uiButton size="sm" type="button" (click)="load()">{{ 'care.materials.retry' | transloco }}</button></p>
      } @else if (items().length === 0) {
        <ui-empty-state icon="book-open" [title]="'care.materials.empty' | transloco" />
      } @else {
        <div class="filters">
          <ui-form-field #t [label]="'care.materials.topic' | transloco">
            <select [id]="t.controlId" [value]="topic()" (change)="topic.set($any($event.target).value)" data-test="topic">
              <option value="">{{ 'care.materials.all' | transloco }}</option>
              @for (x of topics(); track x.code) { <option [value]="x.code">{{ x.title }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #k [label]="'care.materials.kind' | transloco">
            <select [id]="k.controlId" [value]="kind()" (change)="kind.set($any($event.target).value)" data-test="kind">
              <option value="">{{ 'care.materials.all' | transloco }}</option>
              @for (x of kinds(); track x) { <option [value]="x">{{ 'psych.materials.kind.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
        </div>
        <ul class="list">
          @for (m of shown(); track m.id) {
            <li data-test="material">
              <article class="grow">
                <div class="row"><h2>{{ m.title }}</h2> <ui-status-badge>{{ 'psych.materials.kind.' + m.kind | transloco }}</ui-status-badge>
                  <span class="ui-mute small">{{ m.topic }}</span></div>
                @if (m.summary) { <p>{{ m.summary }}</p> }
                @if (opened() === m.id) { <p class="text" data-test="body">{{ m.body }}</p> }
                <div class="row">
                  @if (m.body) {
                    <button uiButton size="sm" type="button" [attr.aria-expanded]="opened() === m.id" (click)="opened.set(opened() === m.id ? null : m.id)" data-test="read">
                      {{ (opened() === m.id ? 'care.materials.collapse' : 'care.materials.read') | transloco }}</button>
                  }
                  @if (m.link) { <a uiButton size="sm" [href]="m.link" target="_blank" rel="noopener noreferrer" data-test="link">{{ 'care.materials.openLink' | transloco }}</a> }
                  @if (m.fileName) {
                    <button uiButton size="sm" type="button" [disabled]="downloading() === m.id" (click)="download(m)" data-test="download">
                      {{ 'care.materials.download' | transloco }}: {{ m.fileName }}</button>
                  }
                </div>
              </article>
            </li>
          } @empty { <li>{{ 'care.materials.nothing' | transloco }}</li> }
        </ul>
      }
    }
  `,
  styles: `${PSYCH_STYLES}
    h2 { font-size: 14px; font-weight: 600; margin: 0; } p { margin: 6px 0; } .notice { margin-bottom: 12px; }
    .text { white-space: pre-line; max-width: 72ch; overflow-wrap: anywhere; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CareMaterials implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly features = inject(PsychFeatures);

  protected readonly items = signal<PublishedMaterialDto[]>([]);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly off = signal(false);
  protected readonly topic = signal('');
  protected readonly kind = signal('');
  protected readonly opened = signal<string | null>(null);
  protected readonly downloading = signal<string | null>(null);
  protected readonly topics = computed(() => [...new Map(this.items().map((m) => [m.topicCode, { code: m.topicCode, title: m.topic }])).values()]
    .sort((a, b) => a.title.localeCompare(b.title, 'uk')));
  protected readonly kinds = computed(() => [...new Set(this.items().map((m) => m.kind))]);
  protected readonly shown = computed(() => this.items().filter((m) => (!this.topic() || m.topicCode === this.topic()) && (!this.kind() || m.kind === this.kind())));

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.loading.set(true);
    this.failed.set(false);
    this.api.listMyPsychMaterials({}, quiet()).subscribe({
      next: (m) => { this.items.set(m); this.loading.set(false); },
      error: (e: unknown) => {
        this.loading.set(false);
        if (isUnavailable(e)) this.unavailable.set(true);
        else if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
        else this.failed.set(true);
      },
    });
  }

  protected download(m: PublishedMaterialDto): void {
    if (this.downloading()) return;
    this.downloading.set(m.id);
    this.api.downloadMyPsychMaterialFile({ body: { materialId: m.id } }, quiet()).subscribe({
      next: (f) => { this.downloading.set(null); saveFile(f, m.fileName ?? ''); },
      error: async (e: HttpErrorResponse) => {
        this.downloading.set(null);
        this.toast.error((await fileProblem(e)) ?? this.i18n.translate('care.materials.downloadFailed'));
      },
    });
  }
}
