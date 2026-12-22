import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ControlCountsDto, ControlRowDto, ControlStepDto, DepartmentDto, OnboardingService, OrgService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { ONBOARDING_STYLES, num } from '../common';
import { OffboardingFeatures } from '../offboarding/offboarding-features';
import { OnboardingFeatures } from '../onboarding-features';

const PAGE_SIZE = 25;
type Issue = 'overdue' | 'approval' | 'documents' | 'settlement' | 'archive';
/** Порядок важливості: за ним рядок отримує назву дії, якщо проблему не вибрано фільтром. */
const ISSUES: Issue[] = ['overdue', 'approval', 'settlement', 'documents', 'archive'];
const EXIT_ONLY: Issue[] = ['settlement', 'archive'];

/** «Контроль справ»: де стоять справи прийому й звільнення, хто має діяти, що прострочено й яких документів бракує. */
@Component({
  selector: 'app-case-control',
  imports: [UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, UiEmptyState, RouterLink, TranslocoPipe, KyivDatePipe],
  template: `
    <ui-page-header [title]="'onboarding.control.title' | transloco" [subtitle]="'onboarding.control.subtitle' | transloco" />

    @if (!features.moduleOn()) {
      <ui-empty-state icon="info" [title]="'onboarding.off.title' | transloco" [description]="'onboarding.off.text' | transloco" />
    } @else {
      <div class="counters" role="group" [attr.aria-label]="'onboarding.control.issues' | transloco" data-test="counters">
        <button type="button" [attr.aria-pressed]="!ls.v('issue')" (click)="setFilter('issue', '')" data-test="issue-all">
          <span class="ui-mono">{{ count('all') }}</span> {{ 'onboarding.control.all' | transloco }}
        </button>
        @for (i of issues(); track i) {
          <button type="button" [attr.aria-pressed]="ls.v('issue') === i" (click)="setFilter('issue', i)" [attr.data-test]="'issue-' + i">
            <span class="ui-mono">{{ count(i) }}</span> {{ 'onboarding.control.issue.' + i | transloco }}
          </button>
        }
      </div>

      <div class="filters">
        @if (canExit()) {
          <ui-form-field #pr [label]="'onboarding.control.process' | transloco">
            <select [id]="pr.controlId" (change)="setProcess($any($event.target).value)" data-test="filter-process">
              <option value="">{{ 'onboarding.list.any' | transloco }}</option>
              @for (p of ['onboarding', 'offboarding']; track p) { <option [value]="p" [selected]="ls.v('process') === p">{{ 'onboarding.control.processes.' + p | transloco }}</option> }
            </select>
          </ui-form-field>
        }
        @if (departments().length) {
          <ui-form-field #dp [label]="'onboarding.list.department' | transloco">
            <select [id]="dp.controlId" (change)="setFilter('departmentId', $any($event.target).value)" data-test="filter-department">
              <option value="">{{ 'onboarding.list.any' | transloco }}</option>
              @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="ls.v('departmentId') === d.id">{{ d.name }}</option> }
            </select>
          </ui-form-field>
        }
      </div>

      <ui-data-table
        [caption]="'onboarding.control.title' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="nextCursor() !== null"
        [loading]="loading()" rowKey="caseId" [emptyTitle]="'onboarding.control.empty' | transloco"
        [emptyDescription]="'onboarding.control.emptyText' | transloco" [loadMoreLabel]="'onboarding.list.more' | transloco"
        [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)">
        <ng-template uiCell="personName" let-row>
          <strong>{{ $any(row).personName }}</strong>
          <div class="ui-mute small">{{ $any(row).positionName }}</div>
        </ng-template>
        <ng-template uiCell="process" let-row>
          {{ 'onboarding.control.processes.' + $any(row).process | transloco }}
          <div class="ui-mute small">{{ 'onboarding.control.anchor.' + $any(row).process | transloco }} <span class="ui-mono">{{ $any(row).anchorDate ? ($any(row).anchorDate | kyivDate) : '—' }}</span></div>
        </ng-template>
        <ng-template uiCell="step" let-row>
          @if ($any(row).step; as s) {
            {{ s.title }}
            <div class="ui-mute small" data-test="row-responsible">{{ responsible(s, $any(row).process) }}
              @if (s.dueDate) { · {{ 'onboarding.task.due' | transloco }} <span class="ui-mono" [class.late]="s.overdue">{{ s.dueDate | kyivDate }}</span> }
            </div>
          } @else {
            <span class="ui-mute">{{ 'onboarding.control.noStep' | transloco }}</span>
          }
        </ng-template>
        <ng-template uiCell="problems" let-row>
          <span class="badges">
            @for (i of problems($any(row)); track i) {
              <ui-status-badge [tone]="i === 'overdue' ? 'bad' : 'warn'">{{ problem($any(row), i) }}</ui-status-badge>
            }
          </span>
        </ng-template>
        <ng-template uiCell="action" let-row>
          <a uiButton size="sm" [routerLink]="[$any(row).process === 'offboarding' ? '/offboarding' : '/onboarding', $any(row).caseId]"
             (click)="ls.opened($any(row).caseId)" data-test="row-action"
             [attr.aria-label]="('onboarding.control.action.' + target($any(row)) | transloco) + ': ' + $any(row).personName">{{ 'onboarding.control.action.' + target($any(row)) | transloco }}</a>
        </ng-template>
      </ui-data-table>
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .counters { display: flex; gap: 8px; flex-wrap: wrap; margin-bottom: 14px; }
    .counters button { border: 1px solid var(--ui-line-2); border-radius: 999px; background: var(--ui-bg); padding: 6px 14px; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); cursor: pointer; }
    .counters button[aria-pressed='true'] { background: var(--ui-acc-2); color: var(--ui-acc); border-color: var(--ui-acc); }
    .counters .ui-mono { font-weight: 600; margin-right: 4px; }
    .badges { display: flex; gap: 6px; flex-wrap: wrap; }
    .small { font-size: 12px; }
    .late { color: var(--ui-bad); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CaseControl implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OnboardingFeatures);
  private readonly offboarding = inject(OffboardingFeatures);

  protected readonly rows = signal<ControlRowDto[]>([]);
  protected readonly counts = signal<ControlCountsDto | null>(null);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly departments = signal<DepartmentDto[]>([]);
  /** Процес, вид проблеми й підрозділ — в адресі: повернення з картки їх відновлює. */
  protected readonly ls = listState('case-control');
  private request = 0;

  protected readonly canExit = computed(() => this.offboarding.moduleOn() && this.auth.hasPermission(PERMISSIONS.offboardingCaseManage));
  protected readonly issues = computed(() => ISSUES.filter((i) => !EXIT_ONLY.includes(i) || (this.canExit() && this.ls.v('process') !== 'onboarding')));

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`onboarding.control.columns.${k}`);
    return [
      { key: 'personName', header: t('person') }, { key: 'process', header: t('process') }, { key: 'departmentName', header: t('department') },
      { key: 'step', header: t('step') }, { key: 'problems', header: t('problems') }, { key: 'action', header: t('action') },
    ];
  })();

  ngOnInit(): void {
    void this.features.load();
    void this.offboarding.load();
    if (this.auth.hasPermission(PERMISSIONS.orgRead)) this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.load(true);
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load(true));
  }

  protected count(key: 'all' | Issue): number { return num(this.counts()?.[key]); }

  protected problems(row: ControlRowDto): Issue[] {
    const has: Record<Issue, boolean> = {
      overdue: num(row.overdue) > 0, approval: num(row.approvals) > 0, documents: num(row.documentsMissing) > 0, settlement: row.settlement, archive: row.archive,
    };
    return ISSUES.filter((i) => has[i]);
  }

  protected problem(row: ControlRowDto, issue: Issue): string {
    const n = issue === 'overdue' ? num(row.overdue) : issue === 'approval' ? num(row.approvals) : num(row.documentsMissing);
    return this.i18n.translate(`onboarding.control.problem.${issue}`, { n });
  }

  /** Дія веде до того, що вибрано фільтром, інакше — до найважливішої проблеми справи. */
  protected target(row: ControlRowDto): Issue {
    const own = this.problems(row);
    const chosen = this.ls.v('issue') as Issue;
    return own.includes(chosen) ? chosen : (own[0] ?? 'overdue');
  }

  protected responsible(s: ControlStepDto, process: string): string {
    if (s.assigneeKind === 'role') return this.i18n.translate(`onboarding.role.${s.assigneeRole}`);
    const kind = this.i18n.translate(`${process === 'offboarding' ? 'offboarding' : 'onboarding'}.assigneeKind.${s.assigneeKind}`);
    return s.assigneeName ? `${kind}: ${s.assigneeName}` : kind;
  }

  protected setFilter(key: 'issue' | 'departmentId', value: string): void {
    this.ls.set({ [key]: value });
    this.load(true);
  }

  /** У прийомі немає розрахунку й особової справи звільнення: такий фільтр скидається разом зі зміною процесу. */
  protected setProcess(process: string): void {
    const drop = process === 'onboarding' && EXIT_ONLY.includes(this.ls.v('issue') as Issue);
    this.ls.set(drop ? { process, issue: '' } : { process });
    this.load(true);
  }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    this.loading.set(true);
    const f = (k: string) => this.ls.v(k) || undefined;
    // Швидка зміна фільтра: відповідь попереднього запиту не перезаписує нову.
    const request = ++this.request;
    this.api.listCaseControl({
      process: f('process'), issue: ISSUES.find((i) => i === this.ls.v('issue')), departmentId: f('departmentId'),
      cursor: reset ? undefined : (this.nextCursor() ?? undefined), limit: PAGE_SIZE,
    }).subscribe({
      next: (page) => {
        if (request !== this.request) return;
        this.counts.set(page.counts);
        this.rows.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!page.nextCursor)) this.load(false);
      },
      error: (e) => { if (request !== this.request) return; this.loading.set(false); if (e?.status === 404) void this.features.refresh(); },
    });
  }
}
