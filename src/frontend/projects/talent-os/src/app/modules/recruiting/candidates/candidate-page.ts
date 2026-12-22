import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateDto, CandidateFileDto, FilesService, RecruitingService } from 'api';
import { AuthService } from '../../../core/auth/auth.service';
import { UiButton, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { AI_TYPES, AiAvailability } from '../../../core/ai/ai-availability.service';
import { ProfileCard } from '../ai/profile-card';
import { ResumeParsePanel } from '../ai/resume-parse-panel';
import { SlaBadge } from '../sla';
import { ContactsDialog } from './contacts-dialog';
import { FormerEmployeeNote } from './former-employee-note';
import { MergeDialog } from './merge-dialog';
import { ReserveCard } from './reserve-card';
import { ToVacancyDialog } from './to-vacancy-dialog';

@Component({
  selector: 'app-candidate-page',
  imports: [
    RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiIcon, UiStatusBadge, HasPermissionDirective, KyivDatePipe, SlaBadge,
    MergeDialog, ContactsDialog, ToVacancyDialog, ProfileCard, ResumeParsePanel, FormerEmployeeNote, ReserveCard,
  ],
  template: `
    @if (candidate(); as c) {
      <ui-page-header [title]="c.fullName" [crumbs]="'candidates.title' | transloco">
        @if (c.mergedIntoId) {
          <a uiButton variant="ghost" [routerLink]="['/recruiting/candidates', c.mergedIntoId]">{{ 'candidates.mergedInto' | transloco }}</a>
        } @else {
          <button *hasPermission="perms.candidateMerge" uiButton type="button" (click)="merging.set(true)" data-test="merge">
            {{ 'candidates.merge' | transloco }}
          </button>
          <button *hasPermission="perms.candidateWrite" uiButton variant="primary" type="button" (click)="applying.set(true)" data-test="to-vacancy">
            {{ 'candidates.toVacancy.open' | transloco }}
          </button>
        }
      </ui-page-header>

      @if (!c.mergedIntoId) { <app-former-employee-note [candidateId]="c.id" /> }

      <div class="grid">
        <section class="card">
          <div class="head"><h2>{{ 'candidates.contacts.heading' | transloco }}</h2>
            @if (!c.mergedIntoId) { <button *hasPermission="perms.candidateWrite" uiButton size="sm" type="button" (click)="editing.set(true)" data-test="contacts-edit">{{ 'candidates.contacts.edit' | transloco }}</button> }
          </div>
          <dl>
            <dt>{{ 'candidates.form.email' | transloco }}</dt><dd>{{ c.email || '—' }}</dd>
            <dt>{{ 'candidates.form.phones' | transloco }}</dt><dd class="ui-mono">{{ c.phones.join(', ') || '—' }}</dd>
            <dt>{{ 'candidates.form.city' | transloco }}</dt><dd>{{ c.city || '—' }}</dd>
            <dt>{{ 'candidates.form.source' | transloco }}</dt><dd>{{ c.sourceName }}</dd>
            <dt>{{ 'candidates.form.consent' | transloco }}</dt><dd class="ui-mono">{{ c.consentGivenOn | kyivDate }}</dd>
            <dt>{{ 'candidates.added' | transloco }}</dt><dd class="ui-mono">{{ c.createdAt | kyivDate: true }}</dd>
          </dl>
        </section>

        <section class="card">
          <div class="head"><h2>{{ 'candidates.files' | transloco }}</h2>
            @if (!c.mergedIntoId) {
              <ng-container *hasPermission="perms.candidateWrite">
                <input #file type="file" hidden accept=".pdf,.doc,.docx,.rtf,.odt,.jpg,.jpeg,.png" (change)="upload(c.id, file)" data-test="file-input" />
                <button uiButton size="sm" type="button" [disabled]="uploading()" (click)="file.click()" data-test="file-add">{{ 'candidates.addResume' | transloco }}</button>
              </ng-container>
            }
          </div>
          @if (c.files.length === 0) { <p class="ui-mute">{{ 'candidates.noFiles' | transloco }}</p> }
          <ul>
            @for (f of c.files; track f.fileId) {
              <li>
                <ui-icon name="file-text" />
                <span class="name">{{ f.name }}</span>
                <span class="ui-mute">{{ 'candidates.fileKind.' + f.kind | transloco }}</span>
                @if (f.scanStatus === 'infected') {
                  <ui-status-badge tone="bad">{{ 'candidates.infected' | transloco }}</ui-status-badge>
                } @else {
                  @if (canParse() && f.kind === 'resume' && (f.scanStatus === 'clean' || f.scanStatus === 'skipped') && !c.mergedIntoId) {
                    <button uiButton size="sm" type="button" class="ai-btn" [disabled]="starting()" (click)="parseResume(c.id, f)" data-test="parse-resume">
                      <ui-icon name="sparkles" [size]="14" /> {{ 'ai.resume.start' | transloco }}
                    </button>
                  }
                  <button *hasPermission="perms.filesRead" uiButton size="sm" type="button" (click)="download(f)" data-test="download">
                    <ui-icon name="download" /> {{ 'candidates.download' | transloco }}
                  </button>
                }
              </li>
            }
          </ul>
        </section>

        @if (resumeTask(); as t) {
          <app-resume-parse-panel class="wide" [candidateId]="c.id" [taskId]="t" (applied)="onApplied($event)" (retry)="retryParse(c)" />
        } @else if (resumeNotApproved()) {
          <p class="wide ui-mute" data-test="ai-not-approved">{{ 'ai.notApproved' | transloco }}</p>
        }

        <app-profile-card class="wide" [candidateId]="c.id" [version]="profileVersion()" />

        <app-reserve-card class="wide" [candidate]="c" (changed)="load()" />

        <section class="card wide">
          <h2>{{ 'candidates.applications' | transloco }}</h2>
          @if (c.applications.length === 0) { <p class="ui-mute">{{ 'candidates.noApplications' | transloco }}</p> }
          <ul>
            @for (a of c.applications; track a.id) {
              <li data-test="application">
                <a [routerLink]="['/recruiting/applications', a.id]">{{ a.vacancyTitle }}</a>
                <span class="ui-mute">{{ a.departmentName }}</span>
                <ui-status-badge [tone]="a.status === 'hired' ? 'ok' : a.status === 'rejected' ? 'bad' : 'accent'">{{ a.stageName }}</ui-status-badge>
                <app-sla-badge [slaDueAt]="a.slaDueAt" [isOverdue]="a.isOverdue" [status]="a.status" />
              </li>
            }
          </ul>
        </section>
      </div>

      @if (applying()) { <app-to-vacancy-dialog [candidate]="c" (closed)="applying.set(false)" (applied)="onApplication()" /> }
      @if (editing()) { <app-contacts-dialog [candidate]="c" (closed)="editing.set(false)" (saved)="onContacts($event)" /> }
      @if (merging()) {
        <app-merge-dialog [targetId]="c.id" [targetName]="c.fullName" (closed)="merging.set(false)" (merged)="onMerged($event)" />
      }
    }
  `,
  styles: `
    .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; }
    .wide { grid-column: 1 / -1; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; }
    .head { display: flex; justify-content: space-between; align-items: center; gap: 8px; min-height: 28px; }
    h2 { font-size: 14px; font-weight: 600; }
    dl { display: grid; grid-template-columns: 160px 1fr; gap: 8px 12px; margin: 0; font-size: 13px; }
    dt { color: var(--ui-mute); } dd { margin: 0; }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
    li { display: flex; gap: 10px; align-items: center; }
    .ai-btn { color: var(--ui-ai); border-color: var(--ui-ai-3); }
    .name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidatePage implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly files = inject(FilesService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly candidate = signal<CandidateDto | null>(null);
  protected readonly merging = signal(false);
  protected readonly applying = signal(false);
  protected readonly editing = signal(false);
  protected readonly uploading = signal(false);
  protected readonly starting = signal(false);
  protected readonly resumeTask = signal<string | null>(null);
  protected readonly profileVersion = signal(0);
  private readonly ai = inject(AiAvailability);
  private readonly canRequest = inject(AuthService).hasPermission(PERMISSIONS.aiRequest);
  /** Кнопку «Розібрати резюме» бачить лише той, хто має дозвіл, коли тип увімкнено й юридичний замок відкрито. */
  protected readonly canParse = computed(() => this.canRequest && this.ai.isAvailable(AI_TYPES.resumeParse, 'candidate'));
  protected readonly resumeNotApproved = computed(() => this.canRequest && this.ai.status(AI_TYPES.resumeParse, 'candidate') === 'not_approved');

  ngOnInit(): void {
    this.load();
    // id задачі (не ПД) пам'ятаємо в сесії, щоб після оновлення сторінки повернутися до пропозиції
    this.resumeTask.set(sessionStorage.getItem(this.storageKey()));
  }

  private storageKey(): string { return `ai.resume-parse.${this.id()}`; }

  protected parseResume(candidateId: string, f: CandidateFileDto): void {
    if (this.starting()) return;
    this.starting.set(true);
    this.api.startResumeParse({ id: candidateId, body: { fileId: f.fileId } }).subscribe({
      next: (r) => {
        this.starting.set(false);
        sessionStorage.setItem(this.storageKey(), r.taskId);
        this.resumeTask.set(r.taskId);
      },
      // 404/409 (тогл вимкнено, замок): повідомлення показав interceptor; ховаємо кнопки за актуальним станом
      error: () => { this.starting.set(false); void this.ai.refresh(); },
    });
  }

  protected retryParse(c: CandidateDto): void {
    const resume = c.files.find((f) => f.kind === 'resume' && (f.scanStatus === 'clean' || f.scanStatus === 'skipped'));
    if (resume) this.parseResume(c.id, resume);
  }

  protected onApplied(c: CandidateDto): void {
    this.candidate.set(c);
    this.profileVersion.update((v) => v + 1);
    this.toast.success(this.i18n.translate('ai.resume.applied'));
  }

  protected load(): void { this.api.getCandidate({ id: this.id() }).subscribe((c) => this.candidate.set(c)); }

  /** Завантаження файлу: `GET /api/v1/files/{id}` → Blob → збереження через тимчасове посилання. */
  protected download(f: CandidateFileDto): void {
    this.files.getFile({ id: f.fileId }).subscribe((body) => {
      const url = URL.createObjectURL(body as unknown as Blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = f.name;
      a.click();
      URL.revokeObjectURL(url);
    });
  }

  protected onApplication(): void {
    this.applying.set(false);
    this.toast.success(this.i18n.translate('apply.done'));
    this.load();
  }

  protected onContacts(c: CandidateDto): void {
    this.editing.set(false);
    this.candidate.set(c);
    this.toast.success(this.i18n.translate('candidates.contacts.saved'));
  }

  /** Резюме, яке надійшло пізніше: додаємо до картки й перечитуємо її. */
  protected upload(id: string, field: HTMLInputElement): void {
    const file = field.files?.[0];
    field.value = '';
    if (!file || this.uploading()) return;
    this.uploading.set(true);
    this.api.uploadCandidateFile({ id, kind: 'resume', body: { file } }).subscribe({
      next: () => { this.uploading.set(false); this.toast.success(this.i18n.translate('candidates.resumeAdded')); this.load(); },
      error: () => this.uploading.set(false),
    });
  }

  protected onMerged(c: CandidateDto): void {
    this.merging.set(false);
    this.candidate.set(c);
    this.toast.success(this.i18n.translate('merge.done'));
  }
}
