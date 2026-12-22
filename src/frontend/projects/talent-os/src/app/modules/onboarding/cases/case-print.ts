import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CaseCardDto, OnboardingService, TaskDto } from 'api';
import { UiButton, UiEmptyState } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { shortTime } from '../common';
import { OnboardingFeatures } from '../onboarding-features';

/**
 * План адаптації для друку (`/onboarding/:id/print`): для людей без комп'ютера, з місцем для дати й підпису. За замовчуванням лише пункти
 * новачка, як у його кабінеті. Коментарів, особистого email, відповідей анкет, оцінок і причини виключення з автоматизації на папері немає.
 */
@Component({
  selector: 'app-onboarding-case-print',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiButton, UiEmptyState],
  template: `
    @if (state() === 'missing') {
      <ui-empty-state icon="info" [title]="'onboarding.case.notFound' | transloco" [description]="'onboarding.case.notFoundText' | transloco">
        <a uiButton routerLink="/onboarding">{{ 'onboarding.list.title' | transloco }}</a>
      </ui-empty-state>
    } @else if (state() === 'error') {
      <ui-empty-state icon="alert" [title]="'onboarding.print.error' | transloco">
        <button uiButton type="button" (click)="load()" data-test="print-retry">{{ 'peek.retry' | transloco }}</button>
      </ui-empty-state>
    } @else if (card(); as c) {
      <div class="bar">
        <a uiButton [routerLink]="['/onboarding', c.id]">{{ 'onboarding.print.back' | transloco }}</a>
        <label class="check"><input type="checkbox" [checked]="all()" (change)="all.set($any($event.target).checked)" data-test="print-all" /> {{ 'onboarding.print.all' | transloco }}</label>
        <span class="grow"></span>
        <button uiButton variant="primary" type="button" (click)="print()" data-test="print">{{ 'onboarding.print.button' | transloco }}</button>
      </div>

      <article class="sheet" data-test="sheet">
        <h1>{{ 'onboarding.print.title' | transloco }}</h1>
        <dl>
          <dt>{{ 'onboarding.print.person' | transloco }}</dt><dd>{{ c.newcomerName }}</dd>
          <dt>{{ 'onboarding.print.position' | transloco }}</dt><dd>{{ c.positionName }}, {{ c.departmentName }}</dd>
          <dt>{{ 'onboarding.case.startDate' | transloco }}</dt><dd>{{ c.startDate ? (c.startDate | kyivDate) : ('onboarding.case.notSet' | transloco) }}@if (c.startDate && c.firstDayTime) { , {{ shortTime(c.firstDayTime) }} }</dd>
          @if (c.workAddress) { <dt>{{ 'onboarding.case.address' | transloco }}</dt><dd>{{ c.workAddress }}</dd> }
          @if (c.meetBy) { <dt>{{ 'onboarding.case.meetBy' | transloco }}</dt><dd>{{ c.meetBy }}</dd> }
          @if (c.managerName) { <dt>{{ 'onboarding.case.manager' | transloco }}</dt><dd>{{ c.managerName }}</dd> }
          @if (c.mentorName) { <dt>{{ 'onboarding.case.mentorLabel' | transloco }}</dt><dd>{{ c.mentorName }}</dd> }
          @if (probation() && c.probationEndDate) { <dt>{{ 'onboarding.case.probationEnd' | transloco }}</dt><dd>{{ c.probationEndDate | kyivDate }}</dd> }
        </dl>

        @for (g of groups(); track g.key) {
          <h2>{{ g.label }}</h2>
          <table [attr.data-test]="'print-' + g.key">
            <thead><tr>
              <th class="n">№</th><th>{{ 'onboarding.print.task' | transloco }}</th>
              @if (all()) { <th class="who">{{ 'onboarding.print.executor' | transloco }}</th> }
              <th class="date">{{ 'onboarding.print.due' | transloco }}</th><th class="date">{{ 'onboarding.print.done' | transloco }}</th><th class="sign">{{ 'onboarding.print.sign' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (t of g.tasks; track t.id; let i = $index) {
                <tr>
                  <td>{{ i + 1 }}</td><td>{{ t.title }}@if (t.description) { <div class="desc">{{ t.description }}</div> }</td>
                  @if (all()) { <td>{{ executor(t) }}</td> }
                  <td>{{ t.dueDate | kyivDate }}</td><td>{{ t.status === 'done' ? (t.doneAt | kyivDate) : '' }}</td><td></td>
                </tr>
              }
            </tbody>
          </table>
        } @empty { <p data-test="print-empty">{{ (all() ? 'onboarding.plan.empty' : 'onboarding.print.emptyMine') | transloco }}</p> }

        @if (probation() && c.checkpoints.length) {
          <h2>{{ 'onboarding.print.checkpoints' | transloco }}</h2>
          <table data-test="print-checkpoints">
            <thead><tr><th>{{ 'onboarding.print.checkpoint' | transloco }}</th><th class="date">{{ 'onboarding.print.date' | transloco }}</th><th class="date">{{ 'onboarding.print.held' | transloco }}</th><th class="sign">{{ 'onboarding.print.sign' | transloco }}</th></tr></thead>
            <tbody>@for (p of c.checkpoints; track p.id) { <tr><td>{{ p.title }}</td><td>{{ p.dueDate | kyivDate }}</td><td>{{ p.meetingHeldAt | kyivDate }}</td><td></td></tr> }</tbody>
          </table>
        }

        <section class="signs" data-test="print-signs">
          <p>{{ 'onboarding.print.agreed' | transloco }}</p>
          @for (s of signers(); track s.role) {
            <div class="signer"><span>{{ s.role }}@if (s.name) { : {{ s.name }} }</span><span class="line">{{ 'onboarding.print.signLine' | transloco }}</span><span class="line">{{ 'onboarding.print.dateLine' | transloco }}</span></div>
          }
        </section>
      </article>
    } @else {
      <p class="ui-mute" role="status">{{ 'onboarding.print.loading' | transloco }}</p>
    }
  `,
  styles: `
    :host { display: block; }
    .bar { display: flex; gap: 12px; align-items: center; margin-bottom: 16px; }
    .grow { flex: 1; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .sheet { max-width: 800px; margin: 0 auto; padding: 32px; border: 1px solid var(--ui-line); background: var(--ui-bg); font-size: 13px; }
    h1 { font-size: 18px; margin: 0 0 12px; }
    h2 { font-size: 14px; margin: 18px 0 6px; break-after: avoid; }
    dl { display: grid; grid-template-columns: 200px 1fr; gap: 4px 12px; margin: 0; }
    dt { color: var(--ui-mute); }
    dd { margin: 0; }
    table { width: 100%; border-collapse: collapse; table-layout: fixed; }
    th, td { border: 1px solid var(--ui-line-2); padding: 6px 8px; text-align: left; vertical-align: top; overflow-wrap: anywhere; }
    th { font-weight: 600; }
    tr { break-inside: avoid; }
    .n { width: 34px; }
    .who { width: 140px; }
    .date { width: 92px; }
    .sign { width: 110px; }
    .desc { color: var(--ui-mute); font-size: 12px; white-space: pre-line; }
    .signs { margin-top: 24px; break-inside: avoid; }
    .signer { display: grid; grid-template-columns: 1fr 180px 130px; gap: 20px; align-items: end; margin-top: 30px; }
    .line { border-top: 1px solid var(--ui-ink); padding-top: 3px; font-size: 11px; color: var(--ui-mute); }
    @media print {
      .bar { display: none; }
      .sheet { max-width: none; border: 0; padding: 0; color: #000; background: #fff; }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CasePrint implements OnInit {
  readonly id = input.required<string>();
  private readonly api = inject(OnboardingService);
  private readonly i18n = inject(TranslocoService);
  private readonly features = inject(OnboardingFeatures);

  protected readonly card = signal<CaseCardDto | null>(null);
  protected readonly state = signal<'loading' | 'ready' | 'missing' | 'error'>('loading');
  /** Усі пункти справи (для кадровика й керівника) замість лише пунктів новачка. */
  protected readonly all = signal(false);
  protected readonly shortTime = shortTime;
  protected readonly probation = this.features.probationOn;

  protected readonly groups = computed(() => {
    const tasks = (this.card()?.tasks ?? []).filter((t) => (this.all() || t.assigneeKind === 'newcomer') && !['not_needed', 'cancelled', 'rejected'].includes(t.status));
    return ['preboarding', 'first_day', 'probation']
      .map((p) => ({ key: p, label: this.i18n.translate(`onboarding.phase.${p}`), tasks: tasks.filter((t) => t.phase === p) }))
      .filter((g) => g.tasks.length > 0);
  });

  protected readonly signers = computed(() => {
    const c = this.card();
    const role = (k: string) => this.i18n.translate(`onboarding.print.signer.${k}`);
    return [
      { role: role('newcomer'), name: c?.newcomerName ?? null },
      { role: role('manager'), name: c?.managerName ?? null },
      ...(c?.mentorName ? [{ role: role('mentor'), name: c.mentorName }] : []),
      { role: role('hr'), name: null },
    ];
  });

  ngOnInit(): void {
    void this.features.load();
    this.load();
  }

  protected load(): void {
    this.state.set('loading');
    this.api.getOnboardingCase({ id: this.id() }).subscribe({
      next: (c) => { this.card.set(c); this.state.set('ready'); },
      error: (e: unknown) => this.state.set(e instanceof HttpErrorResponse && e.status === 404 ? 'missing' : 'error'),
    });
  }

  protected executor(t: TaskDto): string {
    if (t.assigneeKind === 'role') return this.i18n.translate(`onboarding.role.${t.assigneeRole}`);
    return t.assigneeName ?? this.i18n.translate(`onboarding.assigneeKind.${t.assigneeKind}`);
  }

  protected print(): void { window.print(); }
}
