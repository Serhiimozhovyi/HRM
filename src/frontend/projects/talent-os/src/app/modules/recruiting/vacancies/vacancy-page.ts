import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { BoardCardDto, BoardDto, PublicationDto, PublicationTextDto, RecruitingService, StageDto, VacancyDetailDto } from 'api';
import { UiButton, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { MoveDialog } from '../move-dialog';
import { ApplyDialog } from './apply-dialog';
import { AI_TYPES, AiAvailability } from '../../../core/ai/ai-availability.service';
import { InterviewQuestions } from '../ai/interview-questions';
import { ShortlistPanel } from '../ai/shortlist-panel';
import { Board, MoveRequest, ShortlistRequest } from './board';

type Tab = 'board' | 'shortlist' | 'questions' | 'publications';

const todayKyiv = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date());

@Component({
  selector: 'app-vacancy-page',
  imports: [
    ReactiveFormsModule, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiIcon, UiStatusBadge,
    HasPermissionDirective, Board, MoveDialog, ApplyDialog, KyivDatePipe, ShortlistPanel, InterviewQuestions,
  ],
  template: `
    @if (detail(); as d) {
      <ui-page-header [title]="d.vacancy.title" [crumbs]="'vacancies.title' | transloco"
                      [subtitle]="d.vacancy.departmentName">
        <ui-status-badge [tone]="d.vacancy.status === 'open' ? 'ok' : 'neutral'">
          {{ 'vacancies.status.' + d.vacancy.status | transloco }}
        </ui-status-badge>
        <span class="ui-mute ui-mono">{{ 'vacancies.hiredOf' | transloco: { hired: d.vacancy.hired, openings: d.vacancy.openings } }}</span>
        @if (d.vacancy.status === 'open') {
          <button *hasPermission="perms.candidateWrite" uiButton variant="primary" type="button" (click)="applying.set(true)" data-test="add-candidate">
            <ui-icon name="plus" /> {{ 'vacancies.addCandidate' | transloco }}
          </button>
        }
      </ui-page-header>

      <div class="tabs" role="tablist">
        <button role="tab" type="button" [attr.aria-selected]="tab() === 'board'" (click)="tab.set('board')">
          {{ 'vacancies.tabs.board' | transloco }}
        </button>
        @if (showShortlist()) {
          <button role="tab" type="button" [attr.aria-selected]="tab() === 'shortlist'" (click)="tab.set('shortlist')" data-test="tab-shortlist">
            {{ 'vacancies.tabs.shortlist' | transloco }}
          </button>
        }
        <button role="tab" type="button" [attr.aria-selected]="tab() === 'questions'" (click)="tab.set('questions')" data-test="tab-questions">
          {{ 'vacancies.tabs.questions' | transloco }}
        </button>
        <button role="tab" type="button" [attr.aria-selected]="tab() === 'publications'" (click)="openPublications()" data-test="tab-publications">
          {{ 'vacancies.tabs.publications' | transloco }}
        </button>
      </div>

      @if (tab() === 'board') {
        <label class="only"><input type="checkbox" [checked]="onlyShortlist()" (change)="onlyShortlist.set(!onlyShortlist())" data-test="only-shortlist" />
          {{ 'board.onlyShortlist' | transloco }}</label>
        @if (board(); as b) {
          <app-board [columns]="b.columns" [stages]="stages()" [canMove]="canMove" [canShortlist]="canShortlist" [onlyShortlist]="onlyShortlist()"
                     (move)="startMove($event)" (shortlist)="toggleShortlist($event)" />
        }
      } @else if (tab() === 'shortlist') {
        <app-shortlist-panel [vacancyId]="id()" [stages]="stages()" (changed)="loadBoard()" />
      } @else if (tab() === 'questions') {
        <app-interview-questions [vacancyId]="id()" />
      } @else {
        <section class="pubs">
          <div class="card">
            <h2>{{ 'publications.text' | transloco }}</h2>
            @if (text(); as t) {
              <pre data-test="pub-text">{{ t.text }}</pre>
              <button uiButton type="button" (click)="copy(t)" data-test="copy-text"><ui-icon name="copy" /> {{ 'publications.copy' | transloco }}</button>
            }
          </div>
          <div class="card">
            <h2>{{ 'publications.list' | transloco }}</h2>
            @if (d.publications.length === 0) {
              <p class="ui-mute">{{ 'publications.empty' | transloco }}</p>
            }
            <ul>
              @for (p of d.publications; track p.id) {
                <li>
                  <strong>{{ p.site }}</strong>
                  <a [href]="p.url" target="_blank" rel="noopener noreferrer">{{ p.url }}</a>
                  <span class="ui-mute ui-mono">{{ p.publishedOn | kyivDate }}</span>
                  <span class="ui-mute">{{ p.byName }}</span>
                </li>
              }
            </ul>
            <form *hasPermission="perms.publicationWrite" [formGroup]="pubForm" (ngSubmit)="addPublication()" novalidate>
              <ui-form-field #s [label]="'publications.site' | transloco" [required]="true">
                <input [id]="s.controlId" formControlName="site" data-test="pub-site" />
              </ui-form-field>
              <ui-form-field #u [label]="'publications.url' | transloco" [required]="true">
                <input [id]="u.controlId" formControlName="url" type="url" data-test="pub-url" />
              </ui-form-field>
              <ui-form-field #dt [label]="'publications.date' | transloco" [required]="true">
                <input [id]="dt.controlId" formControlName="publishedOn" type="date" />
              </ui-form-field>
              <button uiButton variant="primary" type="submit" [disabled]="pubForm.invalid || busy()" data-test="pub-add">
                {{ 'publications.add' | transloco }}
              </button>
            </form>
          </div>
        </section>
      }

      @if (applying()) {
        <app-apply-dialog [vacancyId]="id()" (closed)="applying.set(false)" (applied)="onApplied()" />
      }
      @if (moving(); as m) {
        <app-move-dialog [applicationId]="m.card.applicationId" [candidateName]="m.card.candidateName"
                         [currentStage]="currentStageOf(m.card)" [stages]="stages()" [initialStage]="m.stage"
                         (closed)="moving.set(null)" (moved)="onMoved()" />
      }
    }
  `,
  styles: `
    .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin-bottom: 14px; }
    .tabs button { border: 0; background: none; padding: 8px 12px; cursor: pointer; font: 500 13px var(--ui-sans); color: var(--ui-mute); border-bottom: 2px solid transparent; }
    .tabs button[aria-selected='true'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
    .only { display: inline-flex; gap: 6px; align-items: center; font-size: 13px; margin-bottom: 10px; }
    .pubs { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; }
    h2 { font-size: 14px; font-weight: 600; }
    pre { white-space: pre-wrap; font: 12px/1.5 var(--ui-sans); margin: 0; background: var(--ui-bg-2); padding: 10px; border-radius: var(--ui-r); }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
    li { display: flex; gap: 10px; flex-wrap: wrap; align-items: baseline; }
    form { display: flex; flex-direction: column; gap: 10px; border-top: 1px solid var(--ui-line); padding-top: 12px; }
    button[uiButton] { align-self: flex-start; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VacancyPage implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly detail = signal<VacancyDetailDto | null>(null);
  protected readonly board = signal<BoardDto | null>(null);
  protected readonly stages = signal<StageDto[]>([]);
  protected readonly text = signal<PublicationTextDto | null>(null);
  protected readonly tab = signal<Tab>('board');
  protected readonly applying = signal(false);
  protected readonly moving = signal<MoveRequest | null>(null);
  protected readonly busy = signal(false);
  private readonly auth = inject(AuthService);
  private readonly ai = inject(AiAvailability);
  protected readonly canMove = this.auth.hasPermission(PERMISSIONS.applicationMove);
  protected readonly canShortlist = this.auth.hasPermission(PERMISSIONS.shortlistWrite);
  protected readonly onlyShortlist = signal(false);
  /** Вкладка «AI short list»: тип увімкнено (або лише замок не відкрито — тоді всередині підказка). */
  protected readonly showShortlist = computed(() => this.ai.status(AI_TYPES.shortlist, 'vacancy') !== 'disabled');

  protected readonly pubForm = new FormGroup({
    site: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    url: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    publishedOn: new FormControl(todayKyiv(), { nonNullable: true, validators: [Validators.required] }),
  });

  /** Колонка, у якій стоїть картка (для виключення поточного етапу з цілей). */
  private readonly stageByCard = computed(() => {
    const map = new Map<string, string>();
    for (const col of this.board()?.columns ?? []) for (const c of col.cards) map.set(c.applicationId, col.stage.code);
    return map;
  });

  ngOnInit(): void {
    this.api.listStages().subscribe((s) => this.stages.set([...s].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder))));
    this.loadDetail();
    this.loadBoard();
  }

  protected currentStageOf(card: BoardCardDto): string { return this.stageByCard().get(card.applicationId) ?? ''; }

  private loadDetail(): void { this.api.getVacancy({ id: this.id() }).subscribe((d) => this.detail.set(d)); }
  protected loadBoard(): void { this.api.getVacancyBoard({ id: this.id() }).subscribe((b) => this.board.set(b)); }

  protected toggleShortlist(r: ShortlistRequest): void {
    this.api.setApplicationShortlist({ id: r.card.applicationId, body: { shortlisted: r.shortlisted } }).subscribe(() => this.loadBoard());
  }

  protected startMove(r: MoveRequest): void { this.moving.set(r); }

  protected onMoved(): void {
    this.moving.set(null);
    this.toast.success(this.i18n.translate('move.done'));
    this.loadBoard();
    this.loadDetail();
  }

  protected onApplied(): void {
    this.applying.set(false);
    this.toast.success(this.i18n.translate('apply.done'));
    this.loadBoard();
    this.loadDetail();
  }

  protected openPublications(): void {
    this.tab.set('publications');
    if (!this.text()) this.api.getPublicationText({ id: this.id() }).subscribe((t) => this.text.set(t));
  }

  protected copy(t: PublicationTextDto): void {
    navigator.clipboard.writeText(t.text).then(
      () => this.toast.success(this.i18n.translate('publications.copied')),
      () => this.toast.error(this.i18n.translate('publications.copyFailed')),
    );
  }

  protected addPublication(): void {
    if (this.pubForm.invalid || this.busy()) return;
    this.busy.set(true);
    const v = this.pubForm.getRawValue();
    this.api.addPublication({ id: this.id(), body: { site: v.site.trim(), url: v.url.trim(), publishedOn: v.publishedOn } }).subscribe({
      next: (p: PublicationDto) => {
        this.busy.set(false);
        this.detail.update((d) => (d ? { ...d, publications: [p, ...d.publications] } : d));
        this.pubForm.patchValue({ site: '', url: '' });
        this.toast.success(this.i18n.translate('publications.added'));
      },
      error: () => this.busy.set(false),
    });
  }
}
